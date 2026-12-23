import { describe, expect, it } from 'vitest'
import { dt, fmt, statusLabel } from './format'

describe('fmt', () => {
  it('prazna vrednost je crtica', () => {
    expect(fmt(null)).toBe('–')
    expect(fmt(undefined)).toBe('–')
    expect(fmt('')).toBe('–')
  })
  it('nula je broj, ne prazna vrednost', () => {
    expect(fmt(0)).toBe('0')
  })
  it('piše hiljade tačkom i decimale zarezom', () => {
    expect(fmt(31500)).toBe('31.500')
    expect(fmt(1234.56, 1)).toBe('1.234,6')
    expect(fmt('840.25', 2)).toBe('840,25')
  })
  it('bez zadatih decimala zaokružuje na ceo broj', () => {
    expect(fmt(12.6)).toBe('13')
  })
})

describe('dt', () => {
  it('prazna vrednost je crtica', () => {
    expect(dt(null)).toBe('–')
    expect(dt('')).toBe('–')
  })
  it('piše dan, mesec i vreme do sekunde', () => {
    expect(dt('2026-03-05T09:07:03')).toMatch(/^05\.\s?03\.,? 09:07:03$/)
  })
})

describe('statusLabel', () => {
  it('prevodi poznat status', () => {
    expect(statusLabel('PartiallyLoaded')).toBe('Delimično utovareno')
  })
  it('nepoznat status ostavlja kakav jeste', () => {
    expect(statusLabel('NoviStatus')).toBe('NoviStatus')
  })
})
