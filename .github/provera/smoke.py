# Prolaz kroz ekrane u datom pregledaču nad pokrenutim servisom (demo podaci, simulacija).
# Upotreba: python smoke.py <firefox|webkit|chromium|msedge> [--vehicle 1|2] [--flow]
# Izlaz: provera-izlaz/<pregledač>/*.png i rezultat.json; izlazni kod 1 ako ijedna provera padne.
import argparse, http.cookiejar, json, os, re, sys, traceback, urllib.error, urllib.request
from playwright.sync_api import sync_playwright, expect

B = os.environ.get('TMS_URL', 'http://localhost:5080')
INIT, PW = os.environ.get('TMS_INIT', 'ProbnaLozinka-2026'), 'Nova-Lozinka-2026x'
ap = argparse.ArgumentParser(); ap.add_argument('browser'); ap.add_argument('--vehicle', type=int, default=1); ap.add_argument('--flow', action='store_true'); ap.add_argument('--empty', action='store_true')
A = ap.parse_args()
OUT = os.path.join('provera-izlaz', A.browser); os.makedirs(OUT, exist_ok=True)
VEH = {1: ('123-AA', '1234', 'U-000001'), 2: ('456-BB', '4321', 'U-000002')}[A.vehicle]

jar = http.cookiejar.CookieJar(); opener = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(jar))
def call(method, path, body=None):
    req = urllib.request.Request(B + '/api' + path, method=method, data=None if body is None else json.dumps(body).encode(), headers={'Content-Type': 'application/json', 'X-Tms-Client': 'provera'})
    try:
        text = opener.open(req).read().decode(); return json.loads(text) if text else None
    except urllib.error.HTTPError as e:
        return {'_status': e.code, '_body': e.read().decode()}
def prepare():
    r = call('POST', '/auth/login', {'username': 'admin', 'password': PW})
    if isinstance(r, dict) and r.get('_status'):
        r = call('POST', '/auth/login', {'username': 'admin', 'password': INIT}); assert not (isinstance(r, dict) and r.get('_status')), f'prijava početnom lozinkom: {r}'
        r = call('POST', '/auth/password', {'current': INIT, 'new': PW}); assert not (isinstance(r, dict) and r.get('_status')), f'promena lozinke: {r}'
    system = call('GET', '/system'); print('servis:', json.dumps(system, ensure_ascii=False))
    if not A.empty:
        s = call('GET', '/sim')['settings']; s['flowLitersPerSecond'] = 25; call('PUT', '/sim/settings', s)
    return system

results, problems = [], []
def check(name, ok, info=''):
    results.append({'provera': name, 'ok': bool(ok), 'info': str(info)[:300]}); print(('  ok   ' if ok else '  PAD  ') + name + (f'  [{str(info)[:200]}]' if info and not ok else ''))
    if not ok: problems.append(name)
def step(name, fn):
    try: fn()
    except Exception as e: check(name, False, f'{type(e).__name__}: {str(e)[:260]}'); traceback.print_exc(limit=2)

SCREENS = ['/pregled', '/nalozi', '/red', '/vozac', '/monitor', '/zalihe', '/porudzbine', '/maticni', '/simulator', '/dnevnik', '/korisnici']

def run():
    prepare()
    with sync_playwright() as p:
        if A.browser == 'msedge': browser = p.chromium.launch(channel='msedge')
        else: browser = getattr(p, A.browser).launch()
        print('pregledač:', A.browser, browser.version)
        ctx = browser.new_context(viewport={'width': 1440, 'height': 900}, locale='sr-Latn-RS', timezone_id='Europe/Belgrade')
        pg = ctx.new_page(); pg.set_default_timeout(15000); errs = []
        pg.on('pageerror', lambda e: errs.append('greška skripte: ' + str(e)[:200]))
        pg.on('console', lambda m: errs.append('konzola: ' + m.text[:200]) if m.type == 'error' else None)
        def settle(ms=900): pg.wait_for_timeout(ms)
        def overflow(): return pg.evaluate('() => document.documentElement.scrollWidth - window.innerWidth')
        def scheme(): return pg.evaluate("() => document.documentElement.getAttribute('data-mantine-color-scheme')")
        def shot(name): pg.screenshot(path=os.path.join(OUT, name + '.png'))
        def set_theme(label):
            pg.locator('header.top').get_by_text(label, exact=True).click(); settle(400)

        # 1. Prijava kroz formu
        def login():
            pg.goto(B + '/'); pg.get_by_label('Korisničko ime').fill('admin'); pg.get_by_label('Lozinka').fill(PW)
            shot('prijava'); pg.get_by_role('button', name=re.compile('Prijav')).click()
            expect(pg.locator('header.top')).to_be_visible(); check('prijava kroz formu', True)
        step('prijava kroz formu', login)

        # 2. Tema: izbor, pamćenje posle ponovnog učitavanja
        def theme():
            pg.goto(B + '/pregled'); settle()
            set_theme('Tamna'); dark = pg.evaluate('() => getComputedStyle(document.body).backgroundColor'); check('tamna tema se uključuje', scheme() == 'dark', scheme())
            pg.reload(); settle(); check('tema se pamti posle ponovnog učitavanja', scheme() == 'dark', scheme())
            set_theme('Svetla'); light = pg.evaluate('() => getComputedStyle(document.body).backgroundColor'); check('svetla tema se vraća', scheme() == 'light' and light != dark, f'{light} / {dark}')
        step('tema', theme)

        # 3. Svi ekrani u obe teme: bez grešaka, bez vodoravnog viška, slova učitana
        for mode, label in (('light', 'Svetla'), ('dark', 'Tamna')):
            def screens():
                pg.goto(B + '/pregled'); settle(500); set_theme(label)
                for path in SCREENS:
                    errs.clear(); pg.goto(B + path); settle(1300)
                    h1 = pg.locator('h1').first.inner_text() if pg.locator('h1').count() else ''
                    bad = pg.locator('text=Greška pri učitavanju').count()
                    font = pg.evaluate("""() => [...document.fonts].some(f => f.family.includes('Manrope') && f.status === 'loaded')""")
                    ok = not errs and overflow() <= 1 and bad == 0 and scheme() == mode and font and (h1 or path == '/monitor')
                    check(f'{mode}: {path}', ok, f'naslov={h1!r} višak={overflow()} tema={scheme()} slova={font} greške={errs[:3]}')
                    if path in ('/pregled', '/zalihe', '/maticni', '/nalozi'): shot(f'{mode}{path.replace("/", "-")}')
            step(f'ekrani, tema {mode}', screens)

        if A.empty:
            browser.close(); return
        # 4. Nalozi: nalog pored liste, kartice, širenje, zatvaranje
        def orders():
            errs.clear(); pg.goto(B + '/nalozi'); pg.get_by_role('link', name='U-000003').click()
            panel = pg.get_by_role('region', name='Nalog U-000003'); expect(panel).to_be_visible()
            panel.get_by_role('tab', name='Dnevnik naloga').click(); settle(500); shot('dark-nalog')
            panel.get_by_role('button', name='Raširi nalog preko liste').click(); settle(300)
            check('nalog se širi preko liste', pg.locator('.split.wide').count() == 1)
            panel.get_by_role('button', name=re.compile('Zatvori')).click(); settle(300)
            check('nalog se zatvara', pg.get_by_role('region', name='Nalog U-000003').count() == 0 and not errs, errs[:3])
        step('nalozi: otvaranje naloga', orders)

        # 5. Meni: grupa Roba vodi na Zalihe
        def menu():
            pg.goto(B + '/pregled'); settle(500); pg.locator('header.top').get_by_role('button', name='Roba').click()
            pg.get_by_role('menuitem', name='Zalihe i poravnanje').click(); pg.wait_for_url('**/zalihe'); check('meni Roba vodi na Zalihe', True)
        step('meni Roba', menu)

        # 6. Upit aplikacije (interni broj prijema): unos sa tastature, Enter potvrđuje
        def prompt():
            errs.clear(); pg.goto(B + '/nalozi?vrsta=TruckReceipt'); pg.get_by_role('link', name='P-000001').click()
            panel = pg.get_by_role('region', name='Nalog P-000001'); expect(panel).to_be_visible()
            panel.get_by_role('button', name='Unesi interni broj i VSPO').click()
            d = pg.get_by_role('dialog', name='Unos'); expect(d).to_be_visible(); number = f'PR-{A.browser[:3].upper()}-1'
            d.locator('input').fill(number); shot('upit'); d.locator('input').press('Enter'); settle(500)
            d = pg.get_by_role('dialog', name='Unos'); expect(d).to_be_visible(); d.locator('input').press('Enter'); settle(900)
            expect(panel.get_by_text(number)).to_be_visible(); check('upit: interni broj upisan', not errs, errs[:3])
        step('upit aplikacije', prompt)

        # 7. Obrazac: nov nalog se otvara i zatvara
        def form():
            pg.goto(B + '/nalozi'); pg.get_by_role('button', name=re.compile('Novi nalog')).click()
            d = pg.get_by_role('dialog'); expect(d).to_be_visible(); expect(d.locator('select').first).to_be_visible(); n = d.locator('select').count(); shot('obrazac')
            pg.keyboard.press('Escape'); settle(400); check('obrazac novog naloga', n >= 2 and pg.get_by_role('dialog').count() == 0, f'izbora={n}')
        step('obrazac novog naloga', form)

        # 8. Tok vozila do točenja, pa Pregled uživo
        if A.flow:
            def flow():
                errs.clear(); pg.goto(B + '/vozac'); settle()
                sel = pg.get_by_role('combobox').first; value = sel.locator('option', has_text=VEH[0]).get_attribute('value'); sel.select_option(value); settle(1200)
                pg.get_by_label(f'PIN vozača za nalog {VEH[2]}').fill(VEH[1]); pg.get_by_role('button', name='Potvrđujem podatke').click()
                expect(pg.get_by_text(re.compile(r'Red\. br\. \d+'))).to_be_visible(); check('čekaonica: PIN i redni broj', True)
                pg.get_by_role('button', name='LPR kamera očitava tablice').click(); settle(1200)
                pg.get_by_role('button', name=re.compile('Kartica na ostrvu')).click(); settle(1500)
                pg.get_by_role('button', name=re.compile(r'Komora \d')).first.click(); settle(1500); shot('tok-vozila')
                pg.goto(B + '/pregled'); live = pg.locator('.arm.live .arm-qty strong').first; expect(live).to_be_visible()
                first = live.inner_text(); pg.wait_for_timeout(5000); second = live.inner_text(); shot('pregled-tocenje')
                check('Pregled uživo: količina raste bez osvežavanja', first != second, f'{first} -> {second}')
                check('tok vozila bez grešaka', not errs, errs[:3])
            step('tok vozila', flow)

        # 9. Uži prozori
        def narrow():
            for width in (1280, 1024, 390):
                pg.set_viewport_size({'width': width, 'height': 800})
                for path in ('/pregled', '/nalozi', '/zalihe'):
                    pg.goto(B + path); settle(1000); check(f'širina {width}: {path} bez viška', overflow() <= 1, overflow())
                if width == 390:
                    pg.get_by_role('button', name='Meni').click(); settle(300); expect(pg.get_by_role('link', name='Nalozi')).to_be_visible(); shot('telefon-meni'); check('telefon: meni se otvara dugmetom', True)
            pg.set_viewport_size({'width': 1440, 'height': 900})
        step('uži prozori', narrow)

        # 10. Lozinka i odjava iz menija korisnika
        def account():
            pg.goto(B + '/pregled'); settle(500); pg.locator('.user-btn').click(); pg.get_by_role('menuitem', name='Lozinka').click()
            d = pg.get_by_role('dialog'); expect(d).to_be_visible(); pg.keyboard.press('Escape'); settle(400)
            pg.locator('.user-btn').click(); pg.get_by_role('menuitem', name='Odjava').click()
            expect(pg.get_by_label('Korisničko ime')).to_be_visible(); check('lozinka i odjava', True)
        step('lozinka i odjava', account)
        browser.close()

try: run()
except Exception as e:
    check('pokretanje provere', False, f'{type(e).__name__}: {str(e)[:300]}'); traceback.print_exc(limit=3)
json.dump({'pregledač': A.browser, 'provera': len(results), 'palo': problems, 'stavke': results}, open(os.path.join(OUT, 'rezultat.json'), 'w', encoding='utf-8'), ensure_ascii=False, indent=1)
print(f'\n{A.browser}: {len(results) - len(problems)} od {len(results)} provera prošlo.' + (f' Palo: {problems}' if problems else ''))
sys.exit(1 if problems else 0)
