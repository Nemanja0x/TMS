import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it, vi } from 'vitest'
import { ApiFailure, type KioskApi } from './api/client'
import { readDeviceKey } from './api/deviceKey'
import type { KioskInfo } from './api/types'
import { App } from './App'
import type { TicketPrinter } from './devices/ticketPrinter'
import { PLAN } from './flow/plan'
import { STEP_SCREENS } from './screens/registry'
import { srLatn } from './i18n/sr-Latn'
import { info, order } from './test/data'

/** Servis za test: svaki poziv se može zameniti; podrazumevano vozilo ima jedan nalog i potvrda daje redni broj 7. */
function service(over: Partial<KioskApi> = {}, kioskInfo: KioskInfo = info) {
  return {
    info: vi.fn(async () => kioskInfo),
    checkIn: vi.fn(async () => [order()]),
    confirm: vi.fn(async () => ({ queueNumber: 7, status: 'Waiting', bay: null })),
    ...over,
  } satisfies KioskApi
}
const open = (api: KioskApi, printer?: TicketPrinter) => render(<App api={api} printer={printer} heartbeatMs={5_000} />)
const button = (name: string | RegExp) => screen.getByRole('button', { name })
const pressCard = async (user: ReturnType<typeof userEvent.setup>, registration = 'NI 123-AA') => user.click(await screen.findByRole('button', { name: new RegExp(registration) }))
const typePin = async (user: ReturnType<typeof userEvent.setup>, pin: string) => {
  for (const d of pin) await user.click(button(`Cifra ${d}`))
}

describe('prijava vozila na kiosku', () => {
  it('kartica, pregled komora, PIN, redni broj; posle toga kiosk čeka sledećeg vozača', async () => {
    const user = userEvent.setup()
    const api = service()
    const printer = { available: false, print: vi.fn(async () => {}) }
    open(api, printer)

    expect(await screen.findByRole('heading', { name: 'Prislonite karticu vozila na čitač' })).toBeInTheDocument()
    expect(screen.getByText('Terminal Proba')).toBeInTheDocument()
    await pressCard(user)
    expect(api.checkIn).toHaveBeenCalledWith('TAG-1001')

    // Podaci naloga: komora 2 je podeljena na dva kupca, a na cisterni je jedna komora sa zbirom.
    expect(await screen.findByRole('heading', { name: 'Proverite podatke naloga' })).toBeInTheDocument()
    expect(screen.getByText('U-000001')).toBeInTheDocument()
    expect(screen.getByText('Marko Petrović')).toBeInTheDocument()
    const tank = screen.getByRole('list', { name: /Raspored komora/ })
    const chambers = within(tank).getAllByRole('listitem')
    expect(chambers.map((c) => c.textContent)).toEqual(['Komora 1Evro dizel (ED)8.000 L', 'Komora 2Evro dizel (ED)8.000 L', 'Komora 3Evro premijum BMB-956.000 L'])
    expect(screen.getByText('Jug Petrol d.o.o.')).toBeInTheDocument()
    expect(screen.getByText('5.000 L')).toBeInTheDocument()
    expect(screen.getByText('Obilaznica 40')).toBeInTheDocument()
    await user.click(button('Podaci su tačni'))

    // PIN se unosi na ekranu i ne prikazuje se; potvrda je moguća tek sa četiri cifre.
    expect(await screen.findByRole('heading', { name: 'Unesite PIN' })).toBeInTheDocument()
    await typePin(user, '123')
    expect(button('Potvrdi PIN')).toBeDisabled()
    await typePin(user, '5')
    await user.click(button('Obriši'))
    await typePin(user, '4')
    // Na ekranu su samo tačke: unete cifre se nigde ne ispisuju.
    expect(screen.getByRole('status', { name: 'Uneto cifara: 4' }).textContent).toBe('')
    await user.click(button('Potvrdi PIN'))
    expect(api.confirm).toHaveBeenCalledWith(1, 'TAG-1001', '1234')

    expect(await screen.findByText('Prijavljeni ste')).toBeInTheDocument()
    expect(screen.getByText('7')).toBeInTheDocument()
    expect(screen.getByText('Nalog U-000001, vozilo NI 123-AA')).toBeInTheDocument()
    expect(screen.getByText('Sačekajte poziv na displeju u čekaonici.')).toBeInTheDocument()
    expect(printer.print).toHaveBeenCalledOnce()

    await user.click(button('Gotovo'))
    expect(await screen.findByRole('heading', { name: 'Prislonite karticu vozila na čitač' })).toBeInTheDocument()
    expect(document.body.textContent).not.toContain('Marko Petrović')
  })

  it('vozilo koje je odmah pozvano vidi na koje ostrvo ide', async () => {
    const user = userEvent.setup()
    open(service({ confirm: vi.fn(async () => ({ queueNumber: 2, status: 'Called', bay: 'A1L' })) }))
    await pressCard(user)
    await user.click(await screen.findByRole('button', { name: 'Podaci su tačni' }))
    await typePin(user, '1234')
    await user.click(button('Potvrdi PIN'))
    expect(await screen.findByText('Pozvani ste na ostrvo A1L.')).toBeInTheDocument()
  })

  it('pogrešan PIN: vozač ostaje na unosu, vidi koliko pokušaja je ostalo i kuca ispočetka', async () => {
    const user = userEvent.setup()
    const confirm = vi.fn<KioskApi['confirm']>().mockRejectedValueOnce(new ApiFailure('pinInvalid', 'x', { left: 4 })).mockResolvedValueOnce({ queueNumber: 9, status: 'Waiting' })
    open(service({ confirm }))
    await pressCard(user)
    await user.click(await screen.findByRole('button', { name: 'Podaci su tačni' }))
    await typePin(user, '0000')
    await user.click(button('Potvrdi PIN'))
    expect(await screen.findByRole('alert')).toHaveTextContent('PIN nije ispravan. Preostalo pokušaja: 4.')
    expect(screen.getByRole('status', { name: 'Uneto cifara: 0' })).toBeInTheDocument()
    await typePin(user, '1234')
    await user.click(button('Potvrdi PIN'))
    expect(await screen.findByText('9')).toBeInTheDocument()
  })

  it('blokiran PIN: poruka sa trajanjem blokade i uputstvom', async () => {
    const user = userEvent.setup()
    open(service({ confirm: vi.fn(async () => Promise.reject(new ApiFailure('pinLocked', 'x', { minutes: 5 }))) }))
    await pressCard(user)
    await user.click(await screen.findByRole('button', { name: 'Podaci su tačni' }))
    await typePin(user, '0000')
    await user.click(button('Potvrdi PIN'))
    expect(await screen.findByRole('heading', { name: 'PIN je blokiran' })).toBeInTheDocument()
    expect(screen.getByText(/Blokada traje još 5 min/)).toBeInTheDocument()
  })

  it('nalog sa preprekom: vozač vidi razlog i uputstvo, a potvrda se ne nudi', async () => {
    const user = userEvent.setup()
    const api = service({ checkIn: vi.fn(async () => [order({ driver: 'Dragan Simić', problems: ['Vozaču je istekao ADR.'] })]) })
    open(api)
    await pressCard(user, 'NI 789-CC')
    expect(await screen.findByRole('heading', { name: 'Nalog ne može biti prijavljen' })).toBeInTheDocument()
    expect(screen.getByRole('alert')).toHaveTextContent('Vozaču je istekao ADR.')
    expect(screen.getByRole('alert')).toHaveTextContent('Javite se dispečeru.')
    expect(screen.queryByRole('button', { name: 'Podaci su tačni' })).not.toBeInTheDocument()
    await user.click(button('Odustani'))
    expect(await screen.findByRole('heading', { name: 'Prislonite karticu vozila na čitač' })).toBeInTheDocument()
    expect(api.confirm).not.toHaveBeenCalled()
  })

  it('više naloga: vozač bira nalog, može nazad na izbor', async () => {
    const user = userEvent.setup()
    const api = service({ checkIn: vi.fn(async () => [order(), order({ shipmentId: 2, number: 'U-000002', pinRequired: false })]) })
    open(api)
    await pressCard(user)
    expect(await screen.findByRole('heading', { name: 'Izaberite nalog' })).toBeInTheDocument()
    expect(button(/Nalog U-000001/)).toHaveTextContent('Broj komora: 3, ukupno 22.000 L')
    await user.click(button(/Nalog U-000002/))
    expect(await screen.findByText('U-000002')).toBeInTheDocument()
    await user.click(button('Nazad'))
    await user.click(await screen.findByRole('button', { name: /Nalog U-000002/ }))
    // Vozač ovog naloga nema PIN: potvrda podataka je dovoljna.
    await user.click(await screen.findByRole('button', { name: 'Podaci su tačni' }))
    expect(await screen.findByText('Prijavljeni ste')).toBeInTheDocument()
    expect(api.confirm).toHaveBeenCalledWith(2, 'TAG-1001', null)
  })

  it('vozač bez PIN-a ne vidi PIN među koracima prijave', async () => {
    const user = userEvent.setup()
    open(service({ checkIn: vi.fn(async () => [order({ pinRequired: false })]) }))
    const steps = () => within(screen.getByRole('list', { name: 'Koraci prijave' })).getAllByRole('listitem').map((li) => li.textContent)
    await screen.findByRole('heading', { name: 'Prislonite karticu vozila na čitač' })
    expect(steps()).toEqual(['Kartica', 'Nalog', 'PIN', 'Redni broj'])
    await pressCard(user)
    await screen.findByRole('heading', { name: 'Proverite podatke naloga' })
    expect(steps()).toEqual(['Kartica', 'Nalog', 'Redni broj'])
  })

  it.each([
    ['nepoznata kartica', new ApiFailure('unknownCard', 'x'), 'Kartica nije prepoznata'],
    ['servis se ne javlja', new ApiFailure('unavailable', 'x'), 'Prijava trenutno nije moguća'],
  ])('%s: poruka sa uputstvom', async (_, failure, title) => {
    const user = userEvent.setup()
    open(service({ checkIn: vi.fn(async () => Promise.reject(failure)) }))
    await pressCard(user)
    expect(await screen.findByRole('heading', { name: title })).toBeInTheDocument()
    await user.click(button('U redu'))
    expect(await screen.findByRole('heading', { name: 'Prislonite karticu vozila na čitač' })).toBeInTheDocument()
  })

  it('vozilo bez naloga i nalog odbijen pri potvrdi', async () => {
    const user = userEvent.setup()
    const checkIn = vi.fn<KioskApi['checkIn']>().mockResolvedValueOnce([]).mockResolvedValue([order({ pinRequired: false })])
    open(service({ checkIn, confirm: vi.fn(async () => Promise.reject(new ApiFailure('rejected', 'x', { reasons: ['Vozilo je blokirano: servis.'] }))) }))
    await pressCard(user)
    expect(await screen.findByRole('heading', { name: 'Nema naloga za prijavu' })).toBeInTheDocument()
    await user.click(button('U redu'))
    await pressCard(user)
    await user.click(await screen.findByRole('button', { name: 'Podaci su tačni' }))
    expect(await screen.findByRole('heading', { name: 'Nalog ne može biti prijavljen' })).toBeInTheDocument()
    expect(screen.getByText('Vozilo je blokirano: servis.')).toBeInTheDocument()
  })
})

describe('vreme na kiosku', () => {
  // Sat je lažan, pa se dodir šalje neposredno: pritisak (po njemu kiosk zna da je vozač tu), pa klik.
  const tap = (element: HTMLElement) => {
    fireEvent.pointerDown(element)
    fireEvent.click(element)
  }
  const start = async (api: KioskApi) => {
    vi.useFakeTimers()
    open(api)
    await act(() => vi.advanceTimersByTimeAsync(10))
  }
  const pass = (seconds: number) => act(() => vi.advanceTimersByTimeAsync(seconds * 1000))

  it('napušten ekran: upozorenje, pa prekid prijave i ekran bez podataka vozača', async () => {
    await start(service())
    tap(button(/NI 123-AA/))
    await pass(0.1)
    expect(screen.getByRole('heading', { name: 'Proverite podatke naloga' })).toBeInTheDocument()
    await pass(49)
    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument()
    await pass(2)
    expect(screen.getByRole('alertdialog', { name: 'Da li ste još tu?' })).toHaveTextContent(/Prijava se prekida za \d+ s\./)
    await pass(10)
    expect(screen.getByRole('heading', { name: 'Prislonite karticu vozila na čitač' })).toBeInTheDocument()
    expect(document.body.textContent).not.toContain('Marko Petrović')
  })

  it('vozač koji je tu nastavlja: dodir vraća odbrojavanje na početak', async () => {
    await start(service())
    tap(button(/NI 123-AA/))
    await pass(52)
    tap(within(screen.getByRole('alertdialog')).getByRole('button', { name: 'Nastavi prijavu' }))
    await pass(1)
    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument()
    await pass(45)
    expect(screen.getByRole('heading', { name: 'Proverite podatke naloga' })).toBeInTheDocument()
  })

  it('ishod stoji zadato vreme, pa se kiosk sam vraća na početak', async () => {
    await start(service({ checkIn: vi.fn(async () => [order({ pinRequired: false })]) }))
    tap(button(/NI 123-AA/))
    await pass(0.1)
    tap(button('Podaci su tačni'))
    await pass(0.5)
    expect(screen.getByText('Prijavljeni ste')).toBeInTheDocument()
    expect(screen.getByText(/Povratak na početak za (19|20) s/)).toBeInTheDocument()
    await pass(21)
    expect(screen.getByRole('heading', { name: 'Prislonite karticu vozila na čitač' })).toBeInTheDocument()
  })

  it('servis koji se ne javlja dok kiosk čeka: vozač to vidi pre nego što prisloni karticu, a kiosk se sam oporavi', async () => {
    const infoCall = vi.fn<KioskApi['info']>().mockResolvedValueOnce(info).mockRejectedValueOnce(new ApiFailure('unavailable', 'x')).mockResolvedValue(info)
    await start(service({ info: infoCall }))
    expect(screen.getByRole('heading', { name: 'Prislonite karticu vozila na čitač' })).toBeInTheDocument()
    await pass(5)
    expect(screen.getByRole('alert')).toHaveTextContent('Prijava trenutno nije moguća')
    await pass(5)
    expect(screen.getByRole('heading', { name: 'Prislonite karticu vozila na čitač' })).toBeInTheDocument()
  })
})

describe('čitač kartica', () => {
  it('pravi čitač: spisak kartica se ne nudi, a kartica stiže kao brz niz tastera', async () => {
    const api = service({}, { ...info, simulation: false, cardReader: 'Keyboard', demoCards: [] })
    open(api)
    await screen.findByRole('heading', { name: 'Prislonite karticu vozila na čitač' })
    await waitFor(() => expect(api.info).toHaveBeenCalled())
    expect(screen.queryByText(/Čitač kartica se simulira/)).not.toBeInTheDocument()
    expect(screen.queryByText('Simulacija')).not.toBeInTheDocument()
    for (const key of [...'TAG-1001', 'Enter']) fireEvent.keyDown(window, { key })
    await waitFor(() => expect(api.checkIn).toHaveBeenCalledWith('TAG-1001'))
    expect(await screen.findByRole('heading', { name: 'Proverite podatke naloga' })).toBeInTheDocument()
  })

  it('sa pravim čitačem tastatura ne unosi PIN (čitač i sam kuca); u simulaciji unosi', async () => {
    const real = service({}, { ...info, simulation: false, cardReader: 'Keyboard', demoCards: [] })
    const first = open(real)
    await screen.findByRole('heading', { name: 'Prislonite karticu vozila na čitač' })
    await waitFor(() => expect(real.info).toHaveBeenCalled())
    for (const key of [...'TAG-1001', 'Enter']) fireEvent.keyDown(window, { key })
    await userEvent.click(await screen.findByRole('button', { name: 'Podaci su tačni' }))
    await screen.findByRole('heading', { name: 'Unesite PIN' })
    await new Promise((r) => setTimeout(r, 80))
    for (const key of '1234') {
      fireEvent.keyDown(window, { key })
      await new Promise((r) => setTimeout(r, 80))
    }
    expect(screen.getByRole('status', { name: 'Uneto cifara: 0' })).toBeInTheDocument()
    first.unmount()

    const user = userEvent.setup()
    const simulated = service()
    open(simulated)
    await pressCard(user)
    await user.click(await screen.findByRole('button', { name: 'Podaci su tačni' }))
    await screen.findByRole('heading', { name: 'Unesite PIN' })
    await user.keyboard('12345{Backspace}{Enter}')
    await waitFor(() => expect(simulated.confirm).toHaveBeenCalledWith(1, 'TAG-1001', '1234'))
  })
})

describe('podešavanje kioska', () => {
  it('kiosk koji servis ne poznaje traži ključ uređaja; posle unosa radi, a ključ se ne prikazuje', async () => {
    const user = userEvent.setup()
    let accepted = false
    const api = service({ info: vi.fn(async () => (accepted && readDeviceKey() === 'pravi-kljuc' ? info : Promise.reject(new ApiFailure('notConnected', 'x')))) })
    open(api)
    expect(await screen.findByText('Kiosk nije povezan sa servisom.')).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Zatvori podešavanje' })).not.toBeInTheDocument()
    const field = screen.getByLabelText('Ključ uređaja')
    expect(field).toHaveAttribute('type', 'password')

    await user.type(field, 'pogresan-kljuc')
    await user.click(button('Poveži kiosk'))
    expect(await screen.findByRole('alert')).toHaveTextContent('Servis ne prihvata ovaj ključ.')
    expect(readDeviceKey()).toBeNull()

    accepted = true
    await user.clear(field)
    await user.type(field, 'pravi-kljuc')
    await user.click(button('Poveži kiosk'))
    expect(await screen.findByRole('heading', { name: 'Prislonite karticu vozila na čitač' })).toBeInTheDocument()
    expect(readDeviceKey()).toBe('pravi-kljuc')
    expect(document.body.innerHTML).not.toContain('pravi-kljuc')
  })

  it('na početnom ekranu vozač bira jezik; u toku prijave izbora nema', async () => {
    const user = userEvent.setup()
    open(service())
    expect(await screen.findByRole('button', { name: 'Srpski' })).toHaveAttribute('aria-pressed', 'true')
    expect(button('English')).toHaveAttribute('aria-pressed', 'false')
    await pressCard(user)
    await screen.findByRole('heading', { name: 'Proverite podatke naloga' })
    expect(screen.queryByRole('button', { name: 'English' })).toBeNull()
  })

  it('adresa za podešavanje otvara ga i na povezanom kiosku; tu se bira tema i uklanja ključ', async () => {
    const user = userEvent.setup()
    window.localStorage.setItem('tms-kiosk-kljuc', 'pravi-kljuc')
    window.history.replaceState(null, '', '/kiosk/#podesavanje')
    open(service())
    expect(await screen.findByText('Kiosk je povezan ključem uređaja.')).toBeInTheDocument()
    await user.click(screen.getByRole('radio', { name: 'Taman' }))
    expect(document.documentElement.dataset.theme).toBe('dark')
    await user.click(screen.getByRole('radio', { name: 'Svetao' }))
    expect(document.documentElement.dataset.theme).toBe('light')
    await user.click(button('Ukloni ključ sa ovog uređaja'))
    expect(readDeviceKey()).toBeNull()
    expect(await screen.findByText(/Kiosk radi pod prijavom operatera/)).toBeInTheDocument()
    await user.click(button('Zatvori podešavanje'))
    expect(await screen.findByRole('heading', { name: 'Prislonite karticu vozila na čitač' })).toBeInTheDocument()
    expect(window.location.hash).toBe('')
  })

  it('dok je podešavanje otvoreno, kucanje ključa se ne tumači kao kartica', async () => {
    const api = service({ info: vi.fn(async () => Promise.reject(new ApiFailure('notConnected', 'x'))) })
    open(api)
    await screen.findByText('Kiosk nije povezan sa servisom.')
    for (const key of [...'TAG-1001', 'Enter']) fireEvent.keyDown(window, { key })
    await new Promise((r) => setTimeout(r, 20))
    expect(api.checkIn).not.toHaveBeenCalled()
  })
})

describe('sastav kioska', () => {
  it('svaki korak plana ima svoj ekran', () => {
    for (const step of PLAN) expect(STEP_SCREENS[step.id], `korak ${step.id}`).toBeTypeOf('function')
  })

  it('svaka poruka ima naslov i tekst u rečniku', () => {
    for (const kind of ['unknownCard', 'noOrders', 'pinLocked', 'alreadyQueued', 'rejected', 'unavailable']) {
      expect(srLatn).toHaveProperty([`message.${kind}.title`])
      expect(srLatn).toHaveProperty([`message.${kind}.text`])
    }
  })
})
