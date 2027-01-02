import { useState } from 'react'
import { Modal } from '@mantine/core'
import { useQuery } from '@tanstack/react-query'
import { api } from '../../api/client'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { FieldForm, type Field } from '../../components/FieldForm'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { t } from '../../i18n'
import { WAY } from '../../lib/bulk'
import { fmt } from '../../lib/format'
import { useRun } from '../../lib/useRun'
import type { EmcsSource, EmcsView } from './types'
import { deep, flat } from './words'

const trader = (part: string, who: string, last: string): Field[] => [
  { k: part + '.name', label: t('{who}: naziv', { who }) },
  { k: part + '.exciseNumber', label: t('{who}: akcizni broj', { who }) },
  { k: part + '.street', label: t('{who}: ulica', { who }) },
  { k: part + '.city', label: t('{who}: mesto', { who }) },
  { k: part + '.postalCode', label: last },
]
const common: Field[] = [
  { k: 'senderCountry', label: t('Zemlja sistema'), hint: t('dva velika slova') },
  { k: 'language', label: t('Jezik podataka'), hint: t('dva mala slova, npr. en') },
  { k: 'exciseProductCode', label: t('Šifra akcizne robe'), hint: t('4 znaka, iz evropskog spiska') },
]
const draftFields = (): Field[] => [
  ...common,
  { k: 'cnCode', label: t('Carinska oznaka (CN)'), hint: t('8 cifara') },
  { k: 'dispatchOffice', label: t('Nadležna služba otpreme'), hint: t('dva slova i 6 znakova') },
  { k: 'dispatchWarehouse', label: t('Broj skladišta otpreme') },
  { k: 'destinationType', label: t('Vrsta odredišta'), hint: t('1 poresko skladište, 2 registrovani primalac, 6 izvoz') },
  { k: 'originType', label: t('Vrsta porekla'), hint: t('1 skladište, 2 uvoz, 3 plaćena akciza') },
  { k: 'transportArrangement', label: t('Ko organizuje prevoz'), hint: t('od 1 do 4, po šemi') },
  { k: 'transportMode', label: t('Način prevoza (šifra)') },
  { k: 'transportUnit', label: t('Transportna jedinica (šifra)') },
  { k: 'guarantorType', label: t('Vrsta garancije'), hint: t('1 pošiljalac') },
  { k: 'journeyTime', label: t('Trajanje puta (šifra)'), hint: t('npr. H12 ili D02') },
  { k: 'packageKind', label: t('Vrsta pakovanja (šifra)') },
  { k: 'invoiceNumber', label: t('Broj fakture ili otpremnice') },
  { k: 'dispatchUtc', label: t('Vreme otpreme'), type: 'date' },
  { k: 'netMassKg', label: t('Neto masa, kg'), type: 'number' },
  { k: 'grossMassKg', label: t('Bruto masa, kg'), type: 'number' },
  { k: 'vehicle', label: t('Vozilo') },
  ...trader('consignor', t('Pošiljalac'), t('Pošiljalac: poštanski broj')),
  ...trader('consignee', t('Primalac'), t('Primalac: poštanski broj')),
]
const reportFields = (): Field[] => [
  { k: 'arc', label: t('Oznaka dokumenta (ARC)') },
  { k: 'sequence', label: t('Redni broj izmene'), type: 'number' },
  ...common,
  { k: 'arrivedOn', label: t('Dan prispeća'), type: 'day' },
  { k: 'conclusion', label: t('Zaključak'), type: 'select', required: true, options: () => [[1, t('primljeno')], [2, t('primljeno sa primedbom')], [3, t('odbijeno')], [4, t('delimično odbijeno')]] },
  { k: 'received', label: t('Primljeno L15'), type: 'number', nullable: true },
  { k: 'refused', label: t('Odbijeno L15'), type: 'number', nullable: true },
  { k: 'reasonCode', label: t('Šifra razloga') },
  { k: 'reasonText', label: t('Objašnjenje razloga') },
  { k: 'destinationOffice', label: t('Nadležna služba odredišta') },
  ...trader('consignee', t('Primalac'), t('Primalac: poštanski broj')),
]

/** Priprema EMCS poruka uz postojeće akcizne dokumente. Slanje ne postoji. */
export function Emcs() {
  const run = useRun()
  const may = useAuth().can('compliance.manage')
  const list = useQuery({ queryKey: ['emcs'], queryFn: () => api<EmcsSource[]>('GET', '/emcs') })
  const [openId, setOpenId] = useState<number | null>(null)
  const view = useQuery({ queryKey: ['emcs', openId], queryFn: () => api<EmcsView>('GET', '/emcs/' + openId), enabled: openId !== null })
  if (!list.data) return <PageState queries={[list]} />
  const prepare = (s: EmcsSource) => run(() => api<EmcsView>('POST', '/emcs/from-document/' + s.id), t('Podaci su pripremljeni.')).then((v) => v && setOpenId(v.draft.id))
  const v = openId !== null ? view.data : undefined
  return (
    <div className="card">
      <p className="notice-line">{t('TMS priprema podatke i XML po javnoj evropskoj šemi. Slanje nacionalnom EMCS sistemu nije napisano.')}</p>
      <DataTable<EmcsSource>
        rows={list.data}
        rowKey={(s) => s.id}
        columns={[
          { title: t('Akcizni dokument'), render: (s) => <>{s.number}<span className="sub">{s.officialNumber ?? t('bez oznake')}</span></> },
          { title: t('Smer'), render: (s) => <>{WAY[s.direction]}<span className="sub">{s.partner}</span></> },
          { title: t('Roba'), render: (s) => s.goods },
          { title: t('Količina L15'), num: true, render: (s) => fmt(s.quantityL15) },
          { title: t('Poruka'), render: (s) => (s.direction === 'Dispatch' ? t('nacrt dokumenta (IE815)') : t('izveštaj o prijemu (IE818)')) },
          { title: '', render: (s) => (s.draftId ? <ActionButton small onClick={() => setOpenId(s.draftId)}>{t('Otvori')}</ActionButton> : may && <ActionButton small primary onClick={() => prepare(s)}>{t('Pripremi')}</ActionButton>) },
        ]}
      />
      {v && (
        <Modal opened onClose={() => setOpenId(null)} size={980} title={t('EMCS uz dokument {number}', { number: v.document })}>
          <p>{v.draft.goods}, {fmt(v.draft.quantity)} L15</p>
          {v.gaps.length > 0 ? <ul className="findings">{v.gaps.map((g) => <li key={g.text}><Pill tone="warn">{t('nedostaje')}</Pill> {g.text}</li>)}</ul> : <p><a href={'/api/emcs/' + v.draft.id + '/xml'}>{t('Preuzmi XML')}</a></p>}
          {may && <FieldForm initial={flat(v.draft, ['consignor', 'consignee'])} fields={v.draft.kind === 'Ie815' ? draftFields() : reportFields()} onSubmit={async (values) => { await run(() => api('PUT', '/emcs/' + v.draft.id, deep(values)), t('Sačuvano.')) }} />}
        </Modal>
      )}
    </div>
  )
}
