// Opis porudžbina i master podataka: kolone tabele, polja forme i početne vrednosti novog zapisa.
// Jedan ekran (EntityView) iz ovog opisa pravi tabelu i formu za svaku vrstu zapisa.
import type { ReactNode } from 'react'
import { api } from '../../api/client'
import type { Arm, Company, Consist, Lookups, Material, Order, Person, Product, Tank, TransportUnit, Vehicle } from '../../api/types'
import { ActionButton } from '../../components/ActionButton'
import type { Field, Option } from '../../components/FieldForm'
import { Pill, StatusPill } from '../../components/Pill'
import { fmt } from '../../lib/format'
import { hasType, nm, ofType, vehicleLabel } from '../../lib/lookups'
import { ask, Cancelled } from '../../lib/prompts'
import type { useRun } from '../../lib/useRun'

type Row = { id: number }
export type EntityTools = { run: ReturnType<typeof useRun>; refreshLookups: () => Promise<void> }
export type EntityDef<T extends Row = Row> = {
  title: string
  path: string
  /** Zapisi ove vrste su u šifarnicima, pa se posle izmene šifarnici čitaju ponovo. */
  inLookups: boolean
  columns: [title: string, render: (x: T) => ReactNode][]
  fields: Field[]
  /** Početne vrednosti novog zapisa. */
  blank: Record<string, unknown>
  /** Dodatna radnja u redu tabele, između „Izmeni" i „Obriši". */
  extra?: (x: T, tools: EntityTools) => ReactNode
}
// Ekran radi sa zapisom bilo koje vrste; tipovi važe unutar opisa jedne vrste.
const define = <T extends Row>(def: EntityDef<T>) => def as unknown as EntityDef

export const MASTER_KEYS = ['companies', 'materials', 'products', 'persons', 'transport-units', 'vehicles', 'consists', 'tanks', 'arms'] as const
export type MasterKey = (typeof MASTER_KEYS)[number]
export type EntityKey = 'orders' | MasterKey

const KINDS: Option[] = [
  ['Liquid', 'Tečnost'],
  ['Gas', 'Gas'],
  ['Solid', 'Čvrsto'],
]
const date = (iso: string) => new Date(iso).toLocaleDateString('sr-Latn-RS')
const pinLocked = (p: Person) => !!p.pinLockedUntilUtc && new Date(p.pinLockedUntilUtc) > new Date()
const FILL: Record<Arm['fill'], string> = { Bottom: 'donje', Top: 'gornje', Hose: 'crevo' }

export function entityDefs(L: Lookups): Record<EntityKey, EntityDef> {
  const company = (type: string) => (): Option[] => ofType(L, type).map((c) => [c.id, c.name])
  const units = (kind: TransportUnit['kind']) => (): Option[] => L.transportUnits.filter((u) => u.kind === kind).map((u) => [u.id, u.registrationNumber])
  const materials = (): Option[] => L.materials.map((m) => [m.id, m.name])
  const products = (): Option[] => L.products.map((p) => [p.id, p.name])

  return {
    orders: define<Order>({
      title: 'Porudžbine',
      path: '/orders',
      inLookups: false,
      columns: [
        ['#', (o) => o.id],
        ['Vrsta', (o) => (o.type === 'Sales' ? 'Prodajna' : 'Porudžbenica')],
        ['ERP', (o) => o.externalId || '–'],
        ['Partner', (o) => nm(L.companies, o.partnerId)],
        ['Roba', (o) => (o.productId ? nm(L.products, o.productId) : nm(L.materials, o.materialId))],
        ['Količina', (o) => (o.contract ? 'ugovorna' : fmt(o.quantity))],
        ['Realizovano', (o) => fmt(o.processedQuantity)],
        ['VIP', (o) => (o.exactQuantity ? 'da' : '–')],
        ['Status', (o) => <StatusPill status={o.status} />],
      ],
      fields: [
        { k: 'type', label: 'Vrsta *', type: 'select', raw: true, required: true, options: () => [['Sales', 'Prodajna porudžbina'], ['Purchase', 'Porudžbenica (kupovna)']] },
        { k: 'externalId', label: 'Broj iz ERP-a' },
        { k: 'partnerId', label: 'Kupac / dobavljač *', type: 'select', options: () => L.companies.filter((c) => hasType(c, 'Customer') || hasType(c, 'Supplier')).map((c) => [c.id, c.name]) },
        { k: 'productId', label: 'Proizvod (prodaja)', type: 'select', options: products },
        { k: 'materialId', label: 'Materijal (kupovina)', type: 'select', options: materials },
        { k: 'quantity', label: 'Količina *', type: 'number' },
        { k: 'uom', label: 'Jedinica mere *' },
        { k: 'deliveryAddress', label: 'Adresa isporuke' },
        { k: 'validTo', label: 'Važi do', type: 'date' },
        { k: 'contract', label: 'Ugovorna (neograničena količina)', type: 'check' },
        { k: 'exactQuantity', label: 'VIP / avansni: tačna količina', type: 'check' },
        { k: 'internalProcurement', label: 'Interna nabavka (knjiži se u ERP)', type: 'check' },
      ],
      blank: { type: 'Sales', uom: 'L15', quantity: 0 },
      extra: (o, { run }) =>
        o.status !== 'Loaded' && (
          <ActionButton small onClick={() => run(() => api('POST', `/orders/${o.id}/loaded`))}>
            Učitana
          </ActionButton>
        ),
    }),
    companies: define<Company>({
      title: 'Kompanije',
      path: '/companies',
      inLookups: true,
      columns: [
        ['Naziv', (c) => c.name],
        ['Tipovi', (c) => c.types],
        ['ERP šifra', (c) => c.externalId || '–'],
        ['Prioritet', (c) => c.priority ?? '–'],
        ['Lokacije', (c) => c.locations.map((l) => l.name).join(', ') || '–'],
      ],
      fields: [
        { k: 'name', label: 'Naziv *' },
        { k: 'types', label: 'Tipovi *', type: 'multi', options: [['Supplier', 'Snabdevač'], ['Carrier', 'Prevoznik'], ['Customer', 'Kupac'], ['Receiver', 'Primalac'], ['Internal', 'Interni']] },
        { k: 'externalId', label: 'ERP šifra' },
        { k: 'priority', label: 'Prioritet u redu (1–3)', type: 'number', nullable: true },
        { k: 'locations', label: 'Lokacije primaoca (JSON: name, address)', type: 'json' },
      ],
      blank: { types: 'Customer', locations: [] },
    }),
    materials: define<Material>({
      title: 'Materijali',
      path: '/materials',
      inLookups: true,
      columns: [
        ['Naziv', (m) => m.name],
        ['Šifra', (m) => m.code || '–'],
        ['Grupa', (m) => m.group],
        ['Gustina 15°C', (m) => fmt(m.density15, 1)],
        ['Vlasnik', (m) => nm(L.companies, m.ownerId)],
        ['Stanje', (m) => <StatusPill status={m.state} />],
      ],
      fields: [
        { k: 'name', label: 'Naziv *' },
        { k: 'code', label: 'Šifra' },
        { k: 'ownerId', label: 'Dobavljač *', type: 'select', options: company('Supplier') },
        { k: 'uom', label: 'Jedinica mere *' },
        { k: 'densityUom', label: 'JM gustine *' },
        { k: 'density15', label: 'Gustina na 15 °C', type: 'number' },
        { k: 'kind', label: 'Tip', type: 'select', raw: true, required: true, options: () => KINDS },
        { k: 'group', label: 'Grupa', type: 'select', raw: true, required: true, options: () => ['Diesel', 'Gasoline', 'Additive', 'Biocomponent', 'Marker', 'JetFuel', 'HeatingOil'].map((x): Option => [x, x]) },
        { k: 'state', label: 'Stanje', type: 'select', raw: true, required: true, options: () => [['Created', 'Kreiran'], ['Valid', 'Važeći'], ['Cancelled', 'Otkazan'], ['Deleted', 'Obrisan']] },
      ],
      blank: { uom: 'L15', densityUom: 'kg/m3', kind: 'Liquid', group: 'Diesel', state: 'Valid' },
    }),
    products: define<Product>({
      title: 'Proizvodi',
      path: '/products',
      inLookups: true,
      columns: [
        ['Naziv', (p) => p.name],
        ['Šifra', (p) => p.code || '–'],
        ['Recept', (p) => p.recipeNumber],
        ['Sastav', (p) => p.components.map((c) => `${nm(L.materials, c.materialId)} ${c.isAdditive ? c.dosageMlPerM3 + ' ml/m3' : c.percent + ' %'}`).join(' + ')],
      ],
      fields: [
        { k: 'name', label: 'Naziv *' },
        { k: 'code', label: 'Šifra' },
        { k: 'ownerId', label: 'Dobavljač *', type: 'select', options: company('Supplier') },
        { k: 'density15', label: 'Gustina *', type: 'number' },
        { k: 'uom', label: 'Jedinica mere *' },
        { k: 'recipeNumber', label: 'Broj recepta', type: 'number' },
        { k: 'kind', label: 'Tip', type: 'select', raw: true, required: true, options: () => KINDS },
        { k: 'components', label: 'Sastav (JSON: materialId, percent, isAdditive, dosageMlPerM3) – zbir udela 100 %, aditivi se ne računaju', type: 'json' },
      ],
      blank: { uom: 'L15', kind: 'Liquid', state: 'Valid', components: [] },
    }),
    persons: define<Person>({
      title: 'Osoblje',
      path: '/persons',
      inLookups: true,
      columns: [
        ['Ime i prezime', (p) => `${p.firstName} ${p.lastName}`],
        ['Prevoznik', (p) => nm(L.companies, p.carrierId)],
        ['ADR važi do', (p) => (p.adrValidUntil ? new Date(p.adrValidUntil) < new Date() ? <Pill tone="bad">{date(p.adrValidUntil)}</Pill> : <span>{date(p.adrValidUntil)}</span> : '–')],
        ['PIN', (p) => (!p.hasPin ? '–' : pinLocked(p) ? <Pill tone="bad">{`blokiran do ${new Date(p.pinLockedUntilUtc!).toLocaleTimeString('sr-Latn-RS', { hour: '2-digit', minute: '2-digit' })}`}</Pill> : 'postavljen')],
        ['Blokiran', (p) => (p.blocked ? 'da' : '–')],
      ],
      extra: (p, { run }) =>
        pinLocked(p) && (
          <ActionButton small onClick={() => run(() => api('POST', `/persons/${p.id}/pin/unlock`), 'Blokada PIN-a je skinuta.')}>
            Odblokiraj PIN
          </ActionButton>
        ),
      fields: [
        { k: 'firstName', label: 'Ime *' },
        { k: 'lastName', label: 'Prezime *' },
        { k: 'carrierId', label: 'Prevoznik *', type: 'select', options: company('Carrier') },
        { k: 'type', label: 'Vrsta', type: 'select', raw: true, required: true, options: () => [['TruckDriver', 'Vozač kamiona'], ['TrainOperator', 'Operater voza'], ['ShipOperator', 'Operater broda'], ['TerminalOperator', 'Operater terminala']] },
        { k: 'adrValidUntil', label: 'ADR važi do', type: 'date' },
        { k: 'pin', label: 'Novi PIN (prazno = bez promene)' },
        { k: 'clearPin', label: 'Ukloni PIN', type: 'check' },
        { k: 'blocked', label: 'Blokiran', type: 'check' },
      ],
      blank: { type: 'TruckDriver' },
    }),
    'transport-units': define<TransportUnit>({
      title: 'Jedinice drumskog transporta',
      path: '/transport-units',
      inLookups: true,
      columns: [
        ['Registracija', (u) => u.registrationNumber],
        ['Naziv', (u) => u.name],
        ['Prevoznik', (u) => nm(L.companies, u.carrierId)],
        ['Punjenje', (u) => [u.topLoading ? 'gornje' : null, u.bottomLoading ? 'donje' : null].filter(Boolean).join(' + ')],
        ['Komore L', (u) => u.compartments.map((c) => fmt(c.capacityL)).join(' / ')],
        ['Kartica', (u) => u.tagSerial || '–'],
        ['Stanje', (u) => (u.blocked ? <Pill tone="bad">blokirano</Pill> : <Pill tone="ok">u redu</Pill>)],
      ],
      fields: [
        { k: 'name', label: 'Ime *' },
        { k: 'registrationNumber', label: 'Registracioni broj *' },
        { k: 'carrierId', label: 'Prevoznik *', type: 'select', options: company('Carrier') },
        { k: 'kind', label: 'Vrsta', type: 'select', raw: true, required: true, options: () => [['Truck', 'Kamion'], ['Trailer', 'Prikolica'], ['SemiTrailer', 'Poluprikolica'], ['Locomotive', 'Lokomotiva'], ['Wagon', 'Vagon cisterna']] },
        { k: 'tareKg', label: 'Tara kg *', type: 'number' },
        { k: 'grossKg', label: 'Bruto kg *', type: 'number' },
        { k: 'massUom', label: 'JM mase *' },
        { k: 'productKind', label: 'Vrsta proizvoda', type: 'select', raw: true, required: true, options: () => KINDS },
        { k: 'adrValidUntil', label: 'ADR važi do', type: 'date' },
        { k: 'tagSerial', label: 'Serijski broj kartice' },
        { k: 'topLoading', label: 'Gornje punjenje', type: 'check' },
        { k: 'bottomLoading', label: 'Donje punjenje', type: 'check' },
        { k: 'compartments', label: 'Komore (JSON: number, capacityL, minQuantityL)', type: 'json' },
      ],
      blank: { kind: 'Truck', massUom: 'kg', productKind: 'Liquid', bottomLoading: true, compartments: [] },
      extra: (u, { run, refreshLookups }) => (
        <ActionButton
          small
          label={`${u.blocked ? 'Odblokiraj' : 'Blokiraj'} ${u.registrationNumber}`}
          onClick={() =>
            run(async () => {
              // Blokada traži razlog; skidanje blokade ne.
              const reason = u.blocked ? '' : await ask('Razlog blokade:', 'kvar')
              if (reason === null) throw new Cancelled()
              await api('POST', `/transport-units/${u.id}/block`, { blocked: !u.blocked, reason })
              await refreshLookups()
            })
          }
        >
          {u.blocked ? 'Odblokiraj' : 'Blokiraj'}
        </ActionButton>
      ),
    }),
    vehicles: define<Vehicle>({
      title: 'Drumska vozila',
      path: '/vehicles',
      inLookups: true,
      columns: [
        ['Kamion', (v) => vehicleLabel(L, v)],
        ['Prikolica', (v) => (v.trailerId ? nm(L.transportUnits, v.trailerId) : '–')],
        ['Poluprikolica', (v) => (v.semiTrailerId ? nm(L.transportUnits, v.semiTrailerId) : '–')],
        ['Prevoznik', (v) => nm(L.companies, v.carrierId)],
      ],
      fields: [
        { k: 'carrierId', label: 'Prevoznik *', type: 'select', options: company('Carrier') },
        { k: 'truckId', label: 'Kamion *', type: 'select', options: units('Truck') },
        { k: 'trailerId', label: 'Prikolica', type: 'select', options: units('Trailer') },
        { k: 'semiTrailerId', label: 'Poluprikolica', type: 'select', options: units('SemiTrailer') },
      ],
      blank: {},
    }),
    consists: define<Consist>({
      title: 'Železničke kompozicije',
      path: '/consists',
      inLookups: true,
      columns: [
        ['Naziv', (c) => c.name],
        ['Lokomotiva', (c) => nm(L.transportUnits, c.locomotiveId)],
        ['Vagoni', (c) => c.wagons.map((w) => `${w.sequence}. ${nm(L.transportUnits, w.unitId)}`).join(', ')],
        ['Prevoznik', (c) => nm(L.companies, c.carrierId)],
      ],
      fields: [
        { k: 'name', label: 'Naziv' },
        { k: 'carrierId', label: 'Prevoznik *', type: 'select', options: company('Carrier') },
        { k: 'locomotiveId', label: 'Lokomotiva *', type: 'select', options: units('Locomotive') },
        { k: 'wagons', label: 'Vagoni po rednom broju (JSON: sequence, unitId) – bar jedan', type: 'json' },
      ],
      blank: { wagons: [] },
    }),
    tanks: define<Tank>({
      title: 'Rezervoari',
      path: '/tanks',
      inLookups: true,
      columns: [
        ['Naziv', (t) => t.name],
        ['Materijal', (t) => nm(L.materials, t.materialId)],
        ['Kapacitet L', (t) => fmt(t.capacityL)],
        ['U radu', (t) => (t.inService ? 'da' : 'ne')],
      ],
      fields: [
        { k: 'name', label: 'Naziv *' },
        { k: 'materialId', label: 'Materijal *', type: 'select', options: materials },
        { k: 'ownerId', label: 'Vlasnik', type: 'select', options: company('Internal') },
        { k: 'capacityL', label: 'Kapacitet L *', type: 'number' },
        { k: 'inService', label: 'U radu', type: 'check' },
      ],
      blank: { inService: true },
    }),
    arms: define<Arm>({
      title: 'Utakačke ruke i dodela rezervoara',
      path: '/arms',
      inLookups: true,
      columns: [
        ['Naziv', (a) => a.name],
        ['Ostrvo', (a) => nm(L.bays, a.bayId)],
        ['Punjenje', (a) => FILL[a.fill]],
        ['Roba', (a) => (a.productId ? nm(L.products, a.productId) : a.materialId ? nm(L.materials, a.materialId) : 'sva roba')],
        ['Dodeljeni rezervoari', (a) => a.tanks.map((t) => `${nm(L.materials, t.materialId)} → ${nm(L.tanks, t.tankId)}`).join('; ') || '–'],
        ['Aktivna', (a) => (a.active && a.recipeActive && a.controllerActive ? 'da' : 'ne')],
      ],
      fields: [
        { k: 'name', label: 'Naziv *' },
        { k: 'bayId', label: 'Ostrvo *', type: 'select', options: () => L.bays.map((b) => [b.id, b.name]) },
        { k: 'fill', label: 'Punjenje', type: 'select', raw: true, required: true, options: () => [['Bottom', 'donje'], ['Top', 'gornje'], ['Hose', 'fleksibilno crevo']] },
        { k: 'meteringSystem', label: 'Merni sistem' },
        { k: 'productId', label: 'Proizvod (utovar)', type: 'select', options: products },
        { k: 'materialId', label: 'Materijal (istovar)', type: 'select', options: materials },
        { k: 'active', label: 'Ruka aktivna', type: 'check' },
        { k: 'controllerActive', label: 'Kontroler aktivan', type: 'check' },
        { k: 'recipeActive', label: 'Recept aktivan', type: 'check' },
        { k: 'tanks', label: 'Dodela rezervoara po komponenti (JSON: materialId, tankId) – bez dodele utovar nije dozvoljen', type: 'json' },
      ],
      blank: { fill: 'Bottom', active: true, controllerActive: true, recipeActive: true, tanks: [] },
    }),
  }
}
