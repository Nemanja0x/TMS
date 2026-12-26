import { describe, expect, it, vi } from 'vitest'
import { keyboardReader, simulatedReader } from './cardReader'

/** Čitač nad lažnim prozorom i satom: testovi sami zadaju kada koji taster stiže. */
function wedge() {
  let now = 0
  let handler: ((event: KeyboardEvent) => void) | null = null
  const target = {
    addEventListener: (_: string, h: EventListener) => void (handler = h as (event: KeyboardEvent) => void),
    removeEventListener: () => void (handler = null),
  }
  const cards: string[] = []
  const stop = keyboardReader({ target: target as never, now: () => now }).listen((tag) => cards.push(tag))
  /** Šalje taster posle `gap` ms; vraća da li ga je čitač zadržao za sebe. */
  const key = (k: string, gap: number, extra: { ctrlKey?: boolean } = {}) => {
    now += gap
    const preventDefault = vi.fn()
    handler?.({ key: k, ctrlKey: false, altKey: false, metaKey: false, preventDefault, stopPropagation: vi.fn(), ...extra } as unknown as KeyboardEvent)
    return preventDefault.mock.calls.length > 0
  }
  const type = (text: string, gap: number) => [...text].map((ch) => key(ch, gap))
  return { cards, key, type, stop }
}

describe('čitač koji se javlja kao tastatura', () => {
  it('brz niz znakova završen Enterom je kartica; Enter ne stiže do ekrana', () => {
    const r = wedge()
    const held = r.type('TAG-1001', 5)
    expect(r.key('Enter', 5)).toBe(true)
    expect(r.cards).toEqual(['TAG-1001'])
    // Prvi znak se ne razlikuje od tastera pa prolazi; ostali su sigurno sa čitača.
    expect(held).toEqual([false, true, true, true, true, true, true, true])
  })

  it('kucanje rukom nije kartica i tasteri prolaze do ekrana', () => {
    const r = wedge()
    expect(r.type('1234', 180)).toEqual([false, false, false, false])
    expect(r.key('Enter', 180)).toBe(false)
    expect(r.cards).toEqual([])
  })

  it('prekratak niz nije kartica', () => {
    const r = wedge()
    r.type('AB1', 5)
    r.key('Enter', 5)
    expect(r.cards).toEqual([])
  })

  it('znak posle pauze počinje novu karticu', () => {
    const r = wedge()
    r.type('XY', 5)
    r.key('T', 400)
    r.type('AG-1002', 5)
    r.key('Enter', 5)
    expect(r.cards).toEqual(['TAG-1002'])
  })

  it('čitač koji karticu završava Tabom, i dve kartice zaredom', () => {
    const r = wedge()
    r.type('04A1B2C3', 4)
    r.key('Tab', 4)
    r.type('TAG-1003', 4)
    r.key('Enter', 4)
    expect(r.cards).toEqual(['04A1B2C3', 'TAG-1003'])
  })

  it('Shift i prečice sa tastature ne ulaze u karticu', () => {
    const r = wedge()
    r.key('Shift', 5)
    r.type('TAG', 5)
    r.key('Shift', 5)
    r.key('c', 5, { ctrlKey: true })
    r.type('-1001', 5)
    r.key('Enter', 5)
    expect(r.cards).toEqual(['TAG-1001'])
  })

  it('posle prekida slušanja kartice se ne javljaju', () => {
    const r = wedge()
    r.stop()
    r.type('TAG-1001', 5)
    r.key('Enter', 5)
    expect(r.cards).toEqual([])
  })
})

describe('simulirani čitač', () => {
  it('karticu javlja onima koji slušaju, dok slušaju', () => {
    const reader = simulatedReader()
    const cards: string[] = []
    const stop = reader.listen((tag) => cards.push(tag))
    reader.present('TAG-1001')
    stop()
    reader.present('TAG-1002')
    expect(cards).toEqual(['TAG-1001'])
  })
})
