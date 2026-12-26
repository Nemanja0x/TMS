# Osnovni prolaz u pravom Safariju (safaridriver + Selenium): prijava, ekrani u obe teme, nalog, upit aplikacije.
import json, os, subprocess, sys, time, traceback
from selenium import webdriver
from selenium.webdriver.common.by import By
from selenium.webdriver.common.keys import Keys

B = os.environ.get('TMS_URL', 'http://localhost:5080'); PW = 'Nova-Lozinka-2026x'
OUT = os.path.join('provera-izlaz', 'safari'); os.makedirs(OUT, exist_ok=True)
results, problems = [], []
def check(name, ok, info=''):
    results.append({'provera': name, 'ok': bool(ok), 'info': str(info)[:300]}); print(('  ok   ' if ok else '  PAD  ') + name + (f'  [{str(info)[:200]}]' if info and not ok else ''))
    if not ok: problems.append(name)

drv = webdriver.Safari(); drv.set_window_position(0, 0); drv.set_window_size(1280, 800)
# Slika prozora kroz upravljač pregledača na ovim mašinama izlazi prazna, pa se uz nju snima i ceo ekran.
def screen(name):
    time.sleep(.6); subprocess.run(['screencapture', '-x', os.path.join(OUT, 'ekran-' + name + '.png')], check=False)
print('pregledač: Safari', drv.capabilities.get('browserVersion'))
def js(code, *args): return drv.execute_script(code, *args)
def wait(cond, secs=15):
    end = time.time() + secs
    while time.time() < end:
        try:
            v = cond()
            if v: return v
        except Exception: pass
        time.sleep(.25)
    raise TimeoutError('uslov nije ispunjen')
def one(css): return drv.find_element(By.CSS_SELECTOR, css)
def by_text(tag, text, root='//'): return drv.find_element(By.XPATH, f"{root}{tag}[normalize-space(.)='{text}']")
def step(name, fn):
    try: fn()
    except Exception as e:
        check(name, False, f'{type(e).__name__}: {str(e)[:240]}'); traceback.print_exc(limit=2)
        try: drv.save_screenshot(os.path.join(OUT, 'pad-' + name.replace(' ', '-').replace(':', '') + '.png'))
        except Exception: pass
scheme = lambda: js("return document.documentElement.getAttribute('data-mantine-color-scheme')")
overflow = lambda: js('return document.documentElement.scrollWidth - window.innerWidth')

# Kontrolna strana bez aplikacije: ako ni ona nije nacrtana na slici ekrana, mašina ne crta sadržaj Safarija i slike ne govore ništa o aplikaciji.
try:
    subprocess.run(['osascript', '-e', 'tell application "Safari" to activate'], check=False, timeout=10)
    drv.get('data:text/html,<body style="margin:0;background:white"><h1 style="font:700 90px sans-serif;margin:60px">KONTROLA 123</h1><div style="width:600px;height:200px;margin:60px;background:crimson"></div></body>')
    time.sleep(3); screen('kontrola')
    print('kontrolna strana:', js('return document.querySelector("h1").getBoundingClientRect().width'))
except Exception as e: print('kontrolna strana nije uspela:', e)

def login():
    drv.get(B + '/'); wait(lambda: one('input[name=username]')).send_keys('admin'); one('input[name=password]').send_keys(PW)
    time.sleep(3); screen('prijava'); one('button[type=submit]').click(); wait(lambda: one('header.top')); check('prijava kroz formu', True)
step('prijava kroz formu', login)

def theme(label, mode):
    by_text('*', label, "//header[contains(@class,'top')]//").click(); wait(lambda: scheme() == mode, 5)
for mode, label in (('light', 'Svetla'), ('dark', 'Tamna')):
    def screens():
        drv.get(B + '/pregled'); wait(lambda: one('h1')); theme(label, mode)
        for path in ['/pregled', '/nalozi', '/red', '/vozac', '/zalihe', '/porudzbine', '/maticni', '/simulator', '/dnevnik', '/korisnici']:
            drv.get(B + path); h1 = wait(lambda: one('h1').text); time.sleep(1.2)
            font = js("return [...document.fonts].some(f => f.family.includes('Manrope') && f.status === 'loaded')")
            bad = js("return document.body.innerText.includes('Greška pri učitavanju')")
            check(f'{mode}: {path}', h1 and overflow() <= 1 and scheme() == mode and font and not bad, f'naslov={h1!r} višak={overflow()} tema={scheme()} slova={font} greška={bad}')
            if path in ('/pregled', '/zalihe', '/nalozi'): screen(f'{mode}{path.replace("/", "-")}')
    step(f'ekrani, tema {mode}', screens)

def remembered():
    drv.refresh(); wait(lambda: one('h1')); check('tema se pamti posle ponovnog učitavanja', scheme() == 'dark', scheme())
step('pamćenje teme', remembered)

def order():
    drv.get(B + '/nalozi'); wait(lambda: drv.find_element(By.LINK_TEXT, 'U-000003')).click(); panel = wait(lambda: one('section.detail'))
    wait(lambda: by_text('button', 'Dnevnik naloga', "//section[contains(@class,'detail')]//")).click(); time.sleep(.6)
    screen('dark-nalog')
    one("section.detail button[aria-label='Raširi nalog preko liste']").click(); time.sleep(.4)
    check('nalog se otvara pored liste i širi', len(drv.find_elements(By.CSS_SELECTOR, '.split.wide')) == 1)
step('nalog', order)

def prompt():
    drv.get(B + '/nalozi?vrsta=TruckReceipt'); wait(lambda: drv.find_element(By.LINK_TEXT, 'P-000001')).click(); wait(lambda: one('section.detail'))
    wait(lambda: by_text('button', 'Unesi interni broj i VSPO', "//section[contains(@class,'detail')]//")).click()
    field = wait(lambda: one('[role=dialog] input')); field.clear(); field.send_keys('PR-SAF-1'); screen('upit'); field.send_keys(Keys.ENTER); time.sleep(.8)
    wait(lambda: one('[role=dialog] input')).send_keys(Keys.ENTER)
    wait(lambda: 'PR-SAF-1' in one('section.detail').text); check('upit: interni broj upisan', True)
step('upit aplikacije', prompt)

def narrow():
    drv.set_window_size(1024, 760)
    for path in ('/pregled', '/nalozi'):
        drv.get(B + path); wait(lambda: one('h1')); time.sleep(1); check(f'širina 1024: {path} bez viška', overflow() <= 1, overflow())
step('uži prozor', narrow)

try: drv.quit()
except Exception: pass
json.dump({'pregledač': 'safari', 'provera': len(results), 'palo': problems, 'stavke': results}, open(os.path.join(OUT, 'rezultat.json'), 'w', encoding='utf-8'), ensure_ascii=False, indent=1)
print(f'\nsafari: {len(results) - len(problems)} od {len(results)} provera prošlo.' + (f' Palo: {problems}' if problems else ''))
sys.exit(1 if problems else 0)
