import { describe, expect, it } from 'vitest'
import { fromLegacyAddress } from './legacyAddress'

describe('stare adrese ekrana', () => {
  it('/#nalozi vodi na /nalozi', () => {
    expect(fromLegacyAddress('/', '#nalozi')).toBe('/nalozi')
    expect(fromLegacyAddress('/', '#korisnici')).toBe('/korisnici')
  })
  it('adresa bez oznake, nepoznata oznaka i oznaka na novoj adresi ostaju kakve jesu', () => {
    expect(fromLegacyAddress('/', '')).toBeNull()
    expect(fromLegacyAddress('/', '#nepoznato')).toBeNull()
    expect(fromLegacyAddress('/', '#//drugi.sajt')).toBeNull()
    expect(fromLegacyAddress('/zalihe', '#nalozi')).toBeNull()
  })
})
