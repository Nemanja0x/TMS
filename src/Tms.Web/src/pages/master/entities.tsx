// Opis porudžbina i master podataka: kolone tabele, polja forme i početne vrednosti novog zapisa.
// Jedan ekran (EntityView) iz ovog opisa pravi tabelu i formu za svaku vrstu zapisa.
import { BIO } from '../../lib/compliance'
import type { ReactNode } from 'react'
import { api } from '../../api/client'
import type { Arm, Company, Consist, Lookups, Material, Order, Person, Product, Tank, TransportUnit, Vehicle } from '../../api/types'
import { ActionButton } from '../../components/ActionButton'
import type { Field, Option } from '../../components/FieldForm'
import { Pill, StatusPill } from '../../components/Pill'
import { locale, t } from '../../i18n'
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
  ['Liquid', t('Tečnost')],
  ['Gas', t('Gas')],
  ['Solid', t('Čvrsto')],
]
const date = (iso: string) => new Date(iso).toLocaleDateString(locale())
const pinLocked = (p: Person) => !!p.pinLockedUntilUtc && new Date(p.pinLockedUntilUtc) > new Date()
const FILL: Record<Arm['fill'], string> = { Bottom: t('donje'), Top: t('gornje'), Hose: t('crevo') }

export function entityDefs(L: Lookups): Record<EntityKey, EntityDef> {
  const company = (type: string) => (): Option[] => ofType(L, type).map((c) => [c.id, c.name])
  const units = (kind: TransportUnit['kind']) => (): Option[] => L.transportUnits.filter((u) => u.kind === kind).map((u) => [u.id, u.registrationNumber])
  const materials = (): Option[] => L.materials.map((m) => [m.id, m.name])
  const products = (): Option[] => L.products.map((p) => [p.id, p.name])

  return {
    orders: define<Order>({
      title: t('Porudžbine'),
      path: '/orders',
      inLookups: false,
      columns: [
        ['#', (o) => o.id],
        [t('Vrsta'), (o) => (o.type === 'Sales' ? t('Prodajna') : t('Porudžbenica'))],
        [t('ERP'), (o) => o.externalId || '–'],
        [t('Partner'), (o) => nm(L.companies, o.partnerId)],
        [t('Roba'), (o) => (o.productId ? nm(L.products, o.productId) : nm(L.materials, o.materialId))],
        [t('Količina'), (o) => (o.contract ? t('ugovorna') : fmt(o.quantity))],
        [t('Realizovano'), (o) => fmt(o.processedQuantity)],
        [t('VIP'), (o) => (o.exactQuantity ? t('da') : '–')],
        [t('Status'), (o) => <StatusPill status={o.status} />],
      ],
      fields: [
        { k: 'type', label: t('Vrsta *'), type: 'select', raw: true, required: true, options: () => [['Sales', t('Prodajna porudžbina')], ['Purchase', t('Porudžbenica (kupovna)')]] },
        { k: 'externalId', label: t('Broj iz ERP-a') },
        { k: 'partnerId', label: t('Kupac / dobavljač *'), type: 'select', options: () => L.companies.filter((c) => hasType(c, 'Customer') || hasType(c, 'Supplier')).map((c) => [c.id, c.name]) },
        { k: 'productId', label: t('Proizvod (prodaja)'), type: 'select', options: products },
        { k: 'materialId', label: t('Materijal (kupovina)'), type: 'select', options: materials },
        { k: 'stockOwnerId', label: t('Vlasnik robe'), hint: t('Iz čije zalihe se izdaje, odnosno kome se knjiži prijem. Prazno: vlasnik rezervoara.'), type: 'select', options: () => L.companies.map((c) => [c.id, c.name]) },
        { k: 'quantity', label: t('Količina *'), type: 'number' },
        { k: 'uom', label: t('Jedinica mere *') },
        { k: 'unitPrice', label: t('Cena za 1000 L15'), hint: t('Za proveru kredita kupca. Prazno: cena nije poznata.'), type: 'number', nullable: true },
        { k: 'deliveryAddress', label: t('Adresa isporuke') },
        { k: 'validTo', label: t('Važi do'), type: 'date' },
        { k: 'contract', label: t('Ugovorna (neograničena količina)'), type: 'check' },
        { k: 'exactQuantity', label: t('VIP / avansni: tačna količina'), type: 'check' },
        { k: 'internalProcurement', label: t('Interna nabavka (knjiži se u ERP)'), type: 'check' },
        { k: 'dutySuspended', label: t('U odloženom plaćanju akcize'), type: 'check' },
      ],
      blank: { type: 'Sales', uom: 'L15', quantity: 0 },
      extra: (o, { run }) =>
        o.status !== 'Loaded' && (
          <ActionButton small onClick={() => run(() => api('POST', `/orders/${o.id}/loaded`))}>
            {t('Učitana')}
          </ActionButton>
        ),
    }),
    companies: define<Company>({
      title: t('Kompanije'),
      path: '/companies',
      inLookups: true,
      columns: [
        [t('Naziv'), (c) => c.name],
        [t('Tipovi'), (c) => c.types],
        [t('ERP šifra'), (c) => c.externalId || '–'],
        [t('Prioritet'), (c) => c.priority ?? '–'],
        [t('Lokacije'), (c) => c.locations.map((l) => l.name).join(', ') || '–'],
      ],
      fields: [
        { k: 'name', label: t('Naziv *') },
        { k: 'types', label: t('Tipovi *'), type: 'multi', options: [['Supplier', t('Snabdevač')], ['Carrier', t('Prevoznik')], ['Customer', t('Kupac')], ['Receiver', t('Primalac')], ['Internal', t('Interni')]] },
        { k: 'externalId', label: t('ERP šifra') },
        { k: 'exciseNumber', label: t('Akcizni broj') },
        { k: 'priority', label: t('Prioritet u redu (1–3)'), type: 'number', nullable: true },
        { k: 'locations', label: t('Lokacije primaoca (JSON: name, address)'), type: 'json' },
      ],
      blank: { types: 'Customer', locations: [] },
    }),
    materials: define<Material>({
      title: t('Materijali'),
      path: '/materials',
      inLookups: true,
      columns: [
        [t('Naziv'), (m) => m.name],
        [t('Šifra'), (m) => m.code || '–'],
        [t('Grupa'), (m) => m.group],
        [t('Gustina 15°C'), (m) => fmt(m.density15, 1)],
        [t('Vlasnik'), (m) => nm(L.companies, m.ownerId)],
        [t('Stanje'), (m) => <StatusPill status={m.state} />],
      ],
      fields: [
        { k: 'name', label: t('Naziv *') },
        { k: 'code', label: t('Šifra') },
        { k: 'ownerId', label: t('Dobavljač *'), type: 'select', options: company('Supplier') },
        { k: 'uom', label: t('Jedinica mere *') },
        { k: 'densityUom', label: t('JM gustine *') },
        { k: 'density15', label: t('Gustina na 15 °C'), type: 'number' },
        { k: 'kind', label: t('Tip'), type: 'select', raw: true, required: true, options: () => KINDS },
        { k: 'group', label: t('Grupa'), type: 'select', raw: true, required: true, options: () => ['Diesel', 'Gasoline', 'Additive', 'Biocomponent', 'Marker', 'JetFuel', 'HeatingOil'].map((x): Option => [x, x]) },
        { k: 'bioKind', label: t('Biogorivo u robi'), type: 'select', raw: true, required: true, options: () => Object.entries(BIO) },
        { k: 'bioPercent', label: t('Udeo biogoriva, %'), type: 'number' },
        { k: 'state', label: t('Stanje'), type: 'select', raw: true, required: true, options: () => [['Created', t('Kreiran')], ['Valid', t('Važeći')], ['Cancelled', t('Otkazan')], ['Deleted', t('Obrisan')]] },
      ],
      blank: { uom: 'L15', densityUom: 'kg/m3', kind: 'Liquid', group: 'Diesel', state: 'Valid' },
    }),
    products: define<Product>({
      title: t('Proizvodi'),
      path: '/products',
      inLookups: true,
      columns: [
        [t('Naziv'), (p) => p.name],
        [t('Šifra'), (p) => p.code || '–'],
        [t('Recept'), (p) => p.recipeNumber],
        [t('Sastav'), (p) => p.components.map((c) => `${nm(L.materials, c.materialId)} ${c.isAdditive ? c.dosageMlPerM3 + ' ml/m3' : c.percent + ' %'}`).join(' + ')],
      ],
      fields: [
        { k: 'name', label: t('Naziv *') },
        { k: 'code', label: t('Šifra') },
        { k: 'ownerId', label: t('Dobavljač *'), type: 'select', options: company('Supplier') },
        { k: 'density15', label: t('Gustina *'), type: 'number' },
        { k: 'uom', label: t('Jedinica mere *') },
        { k: 'recipeNumber', label: t('Broj recepta'), type: 'number' },
        { k: 'kind', label: t('Tip'), type: 'select', raw: true, required: true, options: () => KINDS },
        { k: 'components', label: t('Sastav (JSON: materialId, percent, isAdditive, dosageMlPerM3) – zbir udela 100 %, aditivi se ne računaju'), type: 'json' },
      ],
      blank: { uom: 'L15', kind: 'Liquid', state: 'Valid', components: [] },
    }),
    persons: define<Person>({
      title: t('Osoblje'),
      path: '/persons',
      inLookups: true,
      columns: [
        [t('Ime i prezime'), (p) => `${p.firstName} ${p.lastName}`],
        [t('Prevoznik'), (p) => nm(L.companies, p.carrierId)],
        [t('ADR važi do'), (p) => (p.adrValidUntil ? new Date(p.adrValidUntil) < new Date() ? <Pill tone="bad">{date(p.adrValidUntil)}</Pill> : <span>{date(p.adrValidUntil)}</span> : '–')],
        [t('PIN'), (p) => (!p.hasPin ? '–' : pinLocked(p) ? <Pill tone="bad">{t('blokiran do {time}', { time: new Date(p.pinLockedUntilUtc!).toLocaleTimeString(locale(), { hour: '2-digit', minute: '2-digit' }) })}</Pill> : t('postavljen'))],
        [t('Blokiran'), (p) => (p.blocked ? t('da') : '–')],
      ],
      extra: (p, { run }) =>
        pinLocked(p) && (
          <ActionButton small onClick={() => run(() => api('POST', `/persons/${p.id}/pin/unlock`), t('Blokada PIN-a je skinuta.'))}>
            {t('Odblokiraj PIN')}
          </ActionButton>
        ),
      fields: [
        { k: 'firstName', label: t('Ime *') },
        { k: 'lastName', label: t('Prezime *') },
        { k: 'carrierId', label: t('Prevoznik *'), type: 'select', options: company('Carrier') },
        { k: 'type', label: t('Vrsta'), type: 'select', raw: true, required: true, options: () => [['TruckDriver', t('Vozač kamiona')], ['TrainOperator', t('Operater voza')], ['ShipOperator', t('Operater broda')], ['TerminalOperator', t('Operater terminala')]] },
        { k: 'adrValidUntil', label: t('ADR važi do'), type: 'date' },
        { k: 'pin', label: t('Novi PIN (prazno = bez promene)') },
        { k: 'clearPin', label: t('Ukloni PIN'), type: 'check' },
        { k: 'blocked', label: t('Blokiran'), type: 'check' },
      ],
      blank: { type: 'TruckDriver' },
    }),
    'transport-units': define<TransportUnit>({
      title: t('Jedinice drumskog transporta'),
      path: '/transport-units',
      inLookups: true,
      columns: [
        [t('Registracija'), (u) => u.registrationNumber],
        [t('Naziv'), (u) => u.name],
        [t('Prevoznik'), (u) => nm(L.companies, u.carrierId)],
        [t('Punjenje'), (u) => [u.topLoading ? t('gornje') : null, u.bottomLoading ? t('donje') : null].filter(Boolean).join(' + ')],
        [t('Komore L'), (u) => u.compartments.map((c) => fmt(c.capacityL)).join(' / ')],
        [t('Kartica'), (u) => u.tagSerial || '–'],
        [t('Stanje'), (u) => (u.blocked ? <Pill tone="bad">{t('blokirano')}</Pill> : <Pill tone="ok">{t('u redu')}</Pill>)],
      ],
      fields: [
        { k: 'name', label: t('Naziv *') },
        { k: 'registrationNumber', label: t('Registracioni broj *') },
        { k: 'carrierId', label: t('Prevoznik *'), type: 'select', options: company('Carrier') },
        { k: 'kind', label: t('Vrsta'), type: 'select', raw: true, required: true, options: () => [['Truck', t('Kamion')], ['Trailer', t('Prikolica')], ['SemiTrailer', t('Poluprikolica')], ['Locomotive', t('Lokomotiva')], ['Wagon', t('Vagon cisterna')]] },
        { k: 'tareKg', label: t('Tara kg *'), type: 'number' },
        { k: 'grossKg', label: t('Bruto kg *'), type: 'number' },
        { k: 'massUom', label: t('JM mase *') },
        { k: 'productKind', label: t('Vrsta proizvoda'), type: 'select', raw: true, required: true, options: () => KINDS },
        { k: 'adrValidUntil', label: t('ADR važi do'), type: 'date' },
        { k: 'tagSerial', label: t('Serijski broj kartice') },
        { k: 'topLoading', label: t('Gornje punjenje'), type: 'check' },
        { k: 'bottomLoading', label: t('Donje punjenje'), type: 'check' },
        { k: 'compartments', label: t('Komore (JSON: number, capacityL, minQuantityL)'), type: 'json' },
      ],
      blank: { kind: 'Truck', massUom: 'kg', productKind: 'Liquid', bottomLoading: true, compartments: [] },
      extra: (u, { run, refreshLookups }) => (
        <ActionButton
          small
          label={u.blocked ? t('Odblokiraj {unit}', { unit: u.registrationNumber }) : t('Blokiraj {unit}', { unit: u.registrationNumber })}
          onClick={() =>
            run(async () => {
              // Blokada traži razlog; skidanje blokade ne.
              const reason = u.blocked ? '' : await ask(t('Razlog blokade:'), t('kvar'))
              if (reason === null) throw new Cancelled()
              await api('POST', `/transport-units/${u.id}/block`, { blocked: !u.blocked, reason })
              await refreshLookups()
            })
          }
        >
          {u.blocked ? t('Odblokiraj') : t('Blokiraj')}
        </ActionButton>
      ),
    }),
    vehicles: define<Vehicle>({
      title: t('Drumska vozila'),
      path: '/vehicles',
      inLookups: true,
      columns: [
        [t('Kamion'), (v) => vehicleLabel(L, v)],
        [t('Prikolica'), (v) => (v.trailerId ? nm(L.transportUnits, v.trailerId) : '–')],
        [t('Poluprikolica'), (v) => (v.semiTrailerId ? nm(L.transportUnits, v.semiTrailerId) : '–')],
        [t('Prevoznik'), (v) => nm(L.companies, v.carrierId)],
      ],
      fields: [
        { k: 'carrierId', label: t('Prevoznik *'), type: 'select', options: company('Carrier') },
        { k: 'truckId', label: t('Kamion *'), type: 'select', options: units('Truck') },
        { k: 'trailerId', label: t('Prikolica'), type: 'select', options: units('Trailer') },
        { k: 'semiTrailerId', label: t('Poluprikolica'), type: 'select', options: units('SemiTrailer') },
      ],
      blank: {},
    }),
    consists: define<Consist>({
      title: t('Železničke kompozicije'),
      path: '/consists',
      inLookups: true,
      columns: [
        [t('Naziv'), (c) => c.name],
        [t('Lokomotiva'), (c) => nm(L.transportUnits, c.locomotiveId)],
        [t('Vagoni'), (c) => c.wagons.map((w) => `${w.sequence}. ${nm(L.transportUnits, w.unitId)}`).join(', ')],
        [t('Prevoznik'), (c) => nm(L.companies, c.carrierId)],
      ],
      fields: [
        { k: 'name', label: t('Naziv') },
        { k: 'carrierId', label: t('Prevoznik *'), type: 'select', options: company('Carrier') },
        { k: 'locomotiveId', label: t('Lokomotiva *'), type: 'select', options: units('Locomotive') },
        { k: 'wagons', label: t('Vagoni po rednom broju (JSON: sequence, unitId) – bar jedan'), type: 'json' },
      ],
      blank: { wagons: [] },
    }),
    tanks: define<Tank>({
      title: t('Rezervoari'),
      path: '/tanks',
      inLookups: true,
      columns: [
        [t('Naziv'), (tank) => tank.name],
        [t('Materijal'), (tank) => nm(L.materials, tank.materialId)],
        [t('Vlasnik'), (tank) => <>{nm(L.companies, tank.ownerId)} {tank.commingled && <Pill tone="info">{t('zajednički')}</Pill>}</>],
        [t('Kapacitet L'), (tank) => fmt(tank.capacityL)],
        [t('U radu'), (tank) => (tank.inService ? t('da') : t('ne'))],
      ],
      fields: [
        { k: 'name', label: t('Naziv *') },
        { k: 'materialId', label: t('Materijal *'), type: 'select', options: materials },
        { k: 'ownerId', label: t('Vlasnik'), type: 'select', options: company('Internal') },
        { k: 'capacityL', label: t('Kapacitet L *'), type: 'number' },
        { k: 'inService', label: t('U radu'), type: 'check' },
        { k: 'commingled', label: t('Zajednički: prima robu više vlasnika'), type: 'check' },
        { k: 'requiresRelease', label: t('Utovar tek kada je kvalitet robe odobren'), type: 'check' },
      ],
      blank: { inService: true },
    }),
    arms: define<Arm>({
      title: t('Utakačke ruke i dodela rezervoara'),
      path: '/arms',
      inLookups: true,
      columns: [
        [t('Naziv'), (a) => a.name],
        [t('Ostrvo'), (a) => nm(L.bays, a.bayId)],
        [t('Punjenje'), (a) => FILL[a.fill]],
        [t('Roba'), (a) => (a.productId ? nm(L.products, a.productId) : a.materialId ? nm(L.materials, a.materialId) : t('sva roba'))],
        [t('Dodeljeni rezervoari'), (a) => a.tanks.map((x) => `${nm(L.materials, x.materialId)} → ${nm(L.tanks, x.tankId)}`).join('; ') || '–'],
        [t('Aktivna'), (a) => (a.active && a.recipeActive && a.controllerActive ? t('da') : t('ne'))],
      ],
      fields: [
        { k: 'name', label: t('Naziv *') },
        { k: 'bayId', label: t('Ostrvo *'), type: 'select', options: () => L.bays.map((b) => [b.id, b.name]) },
        { k: 'fill', label: t('Punjenje'), type: 'select', raw: true, required: true, options: () => [['Bottom', t('donje')], ['Top', t('gornje')], ['Hose', t('fleksibilno crevo')]] },
        { k: 'meteringSystem', label: t('Merni sistem') },
        { k: 'productId', label: t('Proizvod (utovar)'), type: 'select', options: products },
        { k: 'materialId', label: t('Materijal (istovar)'), type: 'select', options: materials },
        { k: 'active', label: t('Ruka aktivna'), type: 'check' },
        { k: 'controllerActive', label: t('Kontroler aktivan'), type: 'check' },
        { k: 'recipeActive', label: t('Recept aktivan'), type: 'check' },
        { k: 'tanks', label: t('Dodela rezervoara po komponenti (JSON: materialId, tankId) – bez dodele utovar nije dozvoljen'), type: 'json' },
      ],
      blank: { fill: 'Bottom', active: true, controllerActive: true, recipeActive: true, tanks: [] },
    }),
  }
}
