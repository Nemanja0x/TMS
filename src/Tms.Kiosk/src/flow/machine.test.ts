import { describe, expect, it } from 'vitest'
import { ApiFailure } from '../api/client'
import { order } from '../test/data'
import { INITIAL, transition, type Effect, type Event, type State } from './machine'
import { PLAN, type Session, type Step } from './plan'

/** Propušta niz događaja kroz tok; vraća poslednje stanje i sve radnje koje je tok zatražio. */
function play(events: Event[], plan = PLAN, from: State = INITIAL): { state: State; effects: Effect[] } {
  let state = from
  const effects: Effect[] = []
  for (const event of events) {
    const [next, more] = transition(state, event, plan)
    state = next
    effects.push(...more)
  }
  return { state, effects }
}
const card: Event = { type: 'card', tag: 'TAG-1001' }
const checkedIn = (...shipments: ReturnType<typeof order>[]): Event => ({ type: 'checkedIn', seq: 1, shipments })
const failed = (failure: ApiFailure, seq = 1): Event => ({ type: 'failed', seq, failure })
const toPin: Event[] = [card, checkedIn(order()), { type: 'answer', value: true }]
const toConfirming: Event[] = [...toPin, { type: 'answer', value: '1234' }]

describe('tok prijave', () => {
  it('kartica traži naloge vozila od servisa', () => {
    const { state, effects } = play([{ type: 'card', tag: '  TAG-1001 ' }])
    expect(state).toEqual({ at: 'reading', seq: 1, tag: 'TAG-1001' })
    expect(effects).toEqual([{ type: 'checkIn', seq: 1, tag: 'TAG-1001' }])
  })

  it('jedan nalog sa PIN-om: podaci, PIN, pa potvrda sa karticom i PIN-om', () => {
    expect(play([card, checkedIn(order())]).state).toMatchObject({ at: 'step', step: 'details' })
    expect(play(toPin).state).toMatchObject({ at: 'step', step: 'pin' })
    const { state, effects } = play(toConfirming)
    expect(state.at).toBe('confirming')
    expect(effects.at(-1)).toEqual({ type: 'confirm', seq: 1, shipmentId: 1, tag: 'TAG-1001', pin: '1234' })
  })

  it('vozač bez PIN-a: posle potvrde podataka ide pravo potvrda, bez PIN-a', () => {
    const { state, effects } = play([card, checkedIn(order({ pinRequired: false })), { type: 'answer', value: true }])
    expect(state.at).toBe('confirming')
    expect(effects.at(-1)).toMatchObject({ type: 'confirm', pin: null })
  })

  it('više naloga: prvo izbor naloga; nazad sa podataka vraća na izbor i briše ga', () => {
    const two = [order(), order({ shipmentId: 2, number: 'U-000002' })]
    const chosen = play([card, checkedIn(...two), { type: 'answer', value: 2 }])
    expect(chosen.state).toMatchObject({ at: 'step', step: 'details', session: { shipment: { number: 'U-000002' } } })
    const back = play([{ type: 'back' }], PLAN, chosen.state)
    expect(back.state).toMatchObject({ at: 'step', step: 'order' })
    expect((back.state as { session: Session }).session.shipment).toBeUndefined()
    // Sa prvog koraka nema nazad, a nalog koji nije sa ove kartice se ne može izabrati.
    expect(play([{ type: 'back' }], PLAN, back.state).state).toBe(back.state)
    expect(play([{ type: 'answer', value: 999 }], PLAN, back.state).state).toBe(back.state)
  })

  it('nazad sa PIN-a vraća na podatke i traži novu potvrdu podataka', () => {
    const { state } = play([...toPin, { type: 'back' }])
    expect(state).toMatchObject({ at: 'step', step: 'details' })
    expect((state as { session: Session }).session.accepted).toBeUndefined()
  })

  it('nalog sa preprekom (istekao ADR) se ne može potvrditi', () => {
    const blocked = play([card, checkedIn(order({ problems: ['Vozaču je istekao ADR.'] }))])
    expect(play([{ type: 'answer', value: true }], PLAN, blocked.state).state).toBe(blocked.state)
  })

  it('PIN koji nije 4 do 8 cifara ne ide servisu', () => {
    const atPin = play(toPin)
    for (const value of ['123', '123456789', '12a4', '', null]) expect(play([{ type: 'answer', value }], PLAN, atPin.state).state).toBe(atPin.state)
    expect(play([{ type: 'answer', value: '12345678' }], PLAN, atPin.state).state.at).toBe('confirming')
  })

  it('potvrđen nalog: redni broj i zahtev za listić', () => {
    const confirmation = { queueNumber: 7, status: 'Waiting', bay: null }
    const { state, effects } = play([...toConfirming, { type: 'confirmed', seq: 1, confirmation }])
    expect(state).toMatchObject({ at: 'done', confirmation, shipment: { number: 'U-000001' } })
    expect(effects.at(-1)).toMatchObject({ type: 'ticket', confirmation })
  })

  it('pogrešan PIN vraća na unos sa brojem preostalih pokušaja i bez upisanog PIN-a', () => {
    const { state } = play([...toConfirming, failed(new ApiFailure('pinInvalid', 'PIN nije ispravan.', { left: 3 }))])
    expect(state).toMatchObject({ at: 'step', step: 'pin', note: { kind: 'pinInvalid', left: 3 } })
    expect((state as { session: Session }).session.pin).toBeUndefined()
  })

  it('blokiran PIN, odbijen nalog, nalog već u redu i servis koji se ne javlja završavaju porukom', () => {
    const end = (failure: ApiFailure) => play([...toConfirming, failed(failure)]).state
    expect(end(new ApiFailure('pinLocked', '', { minutes: 5 }))).toMatchObject({ at: 'message', message: { kind: 'pinLocked', minutes: 5 } })
    expect(end(new ApiFailure('rejected', '', { reasons: ['Vozilo je blokirano.'] }))).toMatchObject({ at: 'message', message: { kind: 'rejected', reasons: ['Vozilo je blokirano.'] } })
    expect(end(new ApiFailure('alreadyQueued', ''))).toMatchObject({ at: 'message', message: { kind: 'alreadyQueued' } })
    expect(end(new ApiFailure('unavailable', ''))).toMatchObject({ at: 'message', message: { kind: 'unavailable' } })
  })

  it('nepoznata kartica i vozilo bez naloga završavaju porukom', () => {
    expect(play([card, failed(new ApiFailure('unknownCard', ''))]).state).toMatchObject({ at: 'message', message: { kind: 'unknownCard' } })
    expect(play([card, checkedIn()]).state).toMatchObject({ at: 'message', message: { kind: 'noOrders' } })
  })

  it('nova kartica usred prijave počinje novu prijavu; zakasneli odgovor stare se odbacuje', () => {
    const second = play([...toPin, { type: 'card', tag: 'TAG-1002' }])
    expect(second.state).toEqual({ at: 'reading', seq: 2, tag: 'TAG-1002' })
    expect(play([checkedIn(order())], PLAN, second.state).state).toBe(second.state)
    expect(play([failed(new ApiFailure('unknownCard', ''), 1)], PLAN, second.state).state).toBe(second.state)
  })

  it('broj prijave raste i posle odustajanja, pa odgovor za napuštenu prijavu ne ulazi u sledeću', () => {
    const next = play([card, { type: 'reset' }, card])
    expect(next.state).toEqual({ at: 'reading', seq: 2, tag: 'TAG-1001' })
    expect(play([checkedIn(order())], PLAN, next.state).state).toBe(next.state)
  })

  it('dok se potvrda šalje, kartica se ne čita i prijava se ne prekida', () => {
    const confirming = play(toConfirming).state
    expect(play([{ type: 'card', tag: 'TAG-1002' }], PLAN, confirming).state).toBe(confirming)
    expect(play([{ type: 'reset' }], PLAN, confirming).state).toBe(confirming)
    expect(play([{ type: 'disconnected' }], PLAN, confirming).state).toBe(confirming)
  })

  it('prazna kartica se ne šalje servisu', () => {
    expect(play([{ type: 'card', tag: '   ' }])).toEqual({ state: INITIAL, effects: [] })
  })

  it('odustajanje i istek vremena vraćaju na početak iz svakog koraka i sa svake poruke', () => {
    for (const events of [[card], [card, checkedIn(order())], toPin, [card, checkedIn()], [...toConfirming, { type: 'confirmed', seq: 1, confirmation: { queueNumber: 1, status: 'Waiting' } } as Event]]) {
      expect(play([...events, { type: 'reset' }]).state).toEqual({ at: 'idle', seq: 1 })
    }
  })

  it('kiosk koji servis ne poznaje ne prima kartice dok se ne poveže', () => {
    const off = play([card, failed(new ApiFailure('notConnected', ''))]).state
    expect(off).toEqual({ at: 'notConnected', seq: 1 })
    expect(play([card], PLAN, off).state).toBe(off)
    expect(play([{ type: 'reset' }], PLAN, off).state).toBe(off)
    expect(play([{ type: 'connected' }], PLAN, off).state).toEqual({ at: 'idle', seq: 1 })
    expect(play([{ type: 'disconnected' }]).state).toEqual({ at: 'notConnected', seq: 0 })
    expect(play([{ type: 'connected' }]).state).toBe(INITIAL)
  })
})

describe('plan toka se proširuje bez izmene mašine', () => {
  // Korak kakav bi doneo širi obim kioska: vozač potvrđuje da je pročitao bezbednosno obaveštenje.
  const safety: Step<true> = {
    id: 'safety',
    applies: () => true,
    answer: (s, value) => (value === true ? { ...s, accepted: true } : null),
    clear: (s) => s,
  }
  const wider = [PLAN[0], PLAN[1], safety as Step<never>, PLAN[2]]

  it('nov korak staje na svoje mesto u redosledu, sa povratkom i potvrdom na kraju', () => {
    const atSafety = play([card, checkedIn(order()), { type: 'answer', value: true }], wider)
    expect(atSafety.state).toMatchObject({ at: 'step', step: 'safety' })
    expect(play([{ type: 'answer', value: false }], wider, atSafety.state).state).toBe(atSafety.state)
    const atPin = play([{ type: 'answer', value: true }], wider, atSafety.state)
    expect(atPin.state).toMatchObject({ at: 'step', step: 'pin' })
    expect(play([{ type: 'back' }], wider, atPin.state).state).toMatchObject({ at: 'step', step: 'safety' })
    const sent = play([{ type: 'answer', value: '1234' }], wider, atPin.state)
    expect(sent.state.at).toBe('confirming')
    expect(sent.effects).toEqual([{ type: 'confirm', seq: 1, shipmentId: 1, tag: 'TAG-1001', pin: '1234' }])
  })
})
