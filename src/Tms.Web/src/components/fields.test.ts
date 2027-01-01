import { describe, expect, it } from 'vitest'
import { initialDraft, readValues, type Field } from './fields'

const fields: Field[] = [
  { k: 'name', label: 'Naziv' },
  { k: 'capacity', label: 'Kapacitet', type: 'number' },
  { k: 'minLevel', label: 'Min. nivo', type: 'number', nullable: true },
  { k: 'materialId', label: 'Roba', type: 'select', options: () => [[3, 'Evro dizel'], [4, 'BMB 95']] },
  { k: 'returnCase', label: 'Slučaj', type: 'select', raw: true, required: true, options: () => [['LoadedGoods', 'Povraćaj'], ['Calibration', 'Baždarenje']] },
  { k: 'active', label: 'Aktivan', type: 'check' },
  { k: 'validTo', label: 'Važi do', type: 'date' },
  { k: 'compartments', label: 'Komore', type: 'json' },
  { k: 'types', label: 'Vrste', type: 'multi', options: [['Carrier', 'Prevoznik'], ['Customer', 'Kupac']] },
]

describe('initialDraft', () => {
  it('nov zapis: prazna polja, a obavezan izbor stoji na prvoj stavci', () => {
    expect(initialDraft(fields, {})).toEqual({ name: '', capacity: '', minLevel: '', materialId: '', returnCase: 'LoadedGoods', active: false, validTo: '', compartments: '[]', types: [] })
  })
  it('postojeći zapis: vrednosti iz zapisa', () => {
    const draft = initialDraft(fields, { name: 'R-1', capacity: 5000, minLevel: null, materialId: 4, returnCase: 'Calibration', active: true, compartments: [{ no: 1 }], types: 'Carrier, Customer' })
    expect(draft).toMatchObject({ name: 'R-1', capacity: '5000', minLevel: '', materialId: '4', returnCase: 'Calibration', active: true, types: ['Carrier', 'Customer'] })
    expect(JSON.parse(draft.compartments as string)).toEqual([{ no: 1 }])
  })
})

describe('readValues', () => {
  it('prazan unos: null, osim broja koji je 0 i više vrsta koje su None', () => {
    const draft = initialDraft(fields, {})
    expect(readValues(fields, {}, { ...draft, returnCase: '' })).toEqual({ name: null, capacity: 0, minLevel: null, materialId: null, returnCase: null, active: false, validTo: null, compartments: [], types: 'None' })
  })
  it('popunjen unos pretvara u brojeve, šifre i tekst kakve servis očekuje', () => {
    const values = readValues(fields, {}, { name: 'R-1', capacity: '5000', minLevel: '12.5', materialId: '4', returnCase: 'Calibration', active: true, validTo: '2026-03-05T09:07', compartments: '[{"no":1}]', types: ['Carrier', 'Customer'] })
    expect(values).toEqual({ name: 'R-1', capacity: 5000, minLevel: 12.5, materialId: 4, returnCase: 'Calibration', active: true, validTo: new Date('2026-03-05T09:07').toISOString(), compartments: [{ no: 1 }], types: 'Carrier, Customer' })
  })
  it('čuva polja zapisa koja forma ne prikazuje (npr. verziju)', () => {
    expect(readValues([{ k: 'name', label: 'Naziv' }], { id: 9, version: 4, name: 'staro' }, { name: 'novo' })).toEqual({ id: 9, version: 4, name: 'novo' })
  })
  it('datum se posle učitavanja i čuvanja ne pomera', () => {
    const iso = '2026-03-05T08:07:00.000Z'
    const date: Field[] = [{ k: 'validTo', label: 'Važi do', type: 'date' }]
    expect(readValues(date, {}, initialDraft(date, { validTo: iso }))).toEqual({ validTo: iso })
  })
  it('neispravan JSON baca grešku umesto da pošalje pogrešan zapis', () => {
    expect(() => readValues(fields, {}, { ...initialDraft(fields, {}), compartments: '[{' })).toThrow()
  })
})

describe('izbor više stavki kao niz', () => {
  const list: Field[] = [{ k: 'kinds', label: 'Događaji', type: 'multi', list: true, options: [['A', 'a'], ['B', 'b']] }, { k: 'ids', label: 'Roba', type: 'multi', numbers: true, options: [['7', 'Dizel']] }]
  it('servis dobija niz oznaka, odnosno niz šifara; bez izbora prazan niz', () => {
    expect(readValues(list, {}, initialDraft(list, { kinds: ['A', 'B'], ids: [7] }))).toEqual({ kinds: ['A', 'B'], ids: [7] })
    expect(readValues(list, {}, initialDraft(list, { kinds: [], ids: [] }))).toEqual({ kinds: [], ids: [] })
  })
})
