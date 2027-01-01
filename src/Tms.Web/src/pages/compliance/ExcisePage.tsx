import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Modal, TextInput } from '@mantine/core'
import { Link, useSearchParams } from 'react-router'
import { api } from '../../api/client'
import type { CountryPack, Document, ExciseDocument, ExciseLine, ExciseRate, ExciseReturn } from '../../api/types'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { FieldForm } from '../../components/FieldForm'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { TabBar } from '../../components/TabBar'
import { t } from '../../i18n'
import { PageHeader } from '../../layout/PageHeader'
import { WAY } from '../../lib/bulk'
import { day, EXCISE, UNIT } from '../../lib/compliance'
import { fmt, money } from '../../lib/format'
import { goodsName, nm, useLookups } from '../../lib/lookups'
import { ask, Cancelled } from '../../lib/prompts'
import { terminalDay, useTerminal } from '../../lib/terminal'
import { useRun } from '../../lib/useRun'

type Tab = 'dokumenta' | 'obracun' | 'stope'

/** Akciza: dokumenti koji prate robu u odloženom plaćanju, obračun za period i stope. */
export function ExcisePage() {
  const L = useLookups()
  const run = useRun()
  const { can } = useAuth()
  const [params, setParams] = useSearchParams()
  const tab = (params.get('deo') as Tab | null) ?? 'dokumenta'
  const terminal = useTerminal()
  const packs = useQuery({ queryKey: ['country-packs'], queryFn: () => api<CountryPack[]>('GET', '/country-packs') })
  const documents = useQuery({ queryKey: ['excise', 'documents'], queryFn: () => api<ExciseDocument[]>('GET', '/excise/documents'), refetchInterval: 15000 })
  const rates = useQuery({ queryKey: ['excise', 'rates'], queryFn: () => api<ExciseRate[]>('GET', '/excise/rates') })
  const [period, setPeriod] = useState<{ from: string; to: string } | null>(null)
  const today = terminal.data ? terminalDay(terminal.data.timeZone) : null
  const range = period ?? (today ? { from: today.slice(0, 8) + '01', to: today } : null)
  const result = useQuery({ queryKey: ['excise', 'return', range], queryFn: () => api<ExciseReturn>('GET', `/excise/return?from=${range?.from}&to=${range?.to}`), enabled: tab === 'obracun' && !!range?.from && !!range.to })
  const [edit, setEdit] = useState<ExciseDocument | null>(null)
  const [receive, setReceive] = useState<ExciseDocument | null>(null)
  const [rate, setRate] = useState<Partial<ExciseRate> | null>(null)
  const may = can('compliance.manage')
  const pack = packs.data?.find((p) => p.code === terminal.data?.countryPack) ?? packs.data?.[0]
  const print = (d: ExciseDocument) => run(async () => { const doc = await api<Document>('POST', `/excise/documents/${d.id}/print`); window.open(`/api/documents/${doc.id}/pdf`, '_blank', 'noopener') })
  const cancel = (d: ExciseDocument) =>
    run(async () => {
      const reason = await ask(t('Razlog poništavanja'))
      if (reason === null) throw new Cancelled()
      return api('POST', `/excise/documents/${d.id}/cancel`, { reason })
    }, t('Dokument je poništen.'))
  return (
    <>
      <PageHeader
        title={t('Akciza')}
        middle={<TabBar<Tab> tabs={[['dokumenta', t('Dokumenta')], ['obracun', t('Obračun')], ['stope', t('Stope')]]} value={tab} onChange={(value) => setParams({ deo: value })} />}
        actions={tab === 'stope' && may ? <ActionButton primary onClick={() => setRate({ validFrom: today ?? undefined })}>{t('Nova stopa')}</ActionButton> : undefined}
      />
      {!documents.data || !rates.data || !pack ? (
        <PageState queries={[documents, rates, packs, terminal]} />
      ) : tab === 'dokumenta' ? (
        <div className="card">
          <p className="muted">{t('Paket: {pack}. Dokument nastaje sam kada se utovari ili primi roba po porudžbini u odloženom plaćanju akcize.', { pack: pack.name })}</p>
          <DataTable<ExciseDocument>
            rows={documents.data}
            rowKey={(d) => d.id}
            rowClass={(d) => (d.status === 'Cancelled' ? 'dim' : undefined)}
            columns={[
              { title: t('Broj'), render: (d) => <>{d.number}<span className="sub"><Link to={`/nalozi/${d.shipmentId}`}>{t('nalog')}</Link></span></> },
              { title: t('Oznaka'), render: (d) => d.officialNumber ?? '–' },
              { title: t('Smer'), render: (d) => <>{WAY[d.direction]}<span className="sub">{nm(L.companies, d.partnerId)}</span></> },
              { title: t('Roba'), render: (d) => <>{goodsName(L, d)}<span className="sub">{d.fiscalCode}</span></> },
              { title: t('Količina L15'), num: true, render: (d) => <>{fmt(d.quantityL15)}{d.status === 'Received' && d.receivedL15 !== d.quantityL15 && <span className="sub">{t('primljeno {n}', { n: fmt(d.receivedL15) })}</span>}</> },
              { title: t('Stanje'), render: (d) => <><Pill tone={EXCISE[d.status][1]}>{EXCISE[d.status][0]}</Pill>{d.reportDue && d.status !== 'Received' && d.status !== 'Cancelled' && <span className="sub">{t('izveštaj do {day}', { day: day(d.reportDue) })}</span>}</> },
              {
                title: '',
                render: (d) => (
                  <div className="row">
                    {may && d.status === 'Draft' && d.direction === 'Dispatch' && <ActionButton small primary onClick={() => run(() => api('POST', `/excise/documents/${d.id}/submit`), t('Oznaka je dobijena.'))}>{t('Zatraži oznaku')}</ActionButton>}
                    {may && d.status === 'Accepted' && <ActionButton small primary onClick={() => setReceive(d)}>{t('Potvrdi prijem')}</ActionButton>}
                    {may && (d.status === 'Draft' || d.status === 'Accepted') && <ActionButton small onClick={() => setEdit(d)}>{t('Izmeni')}</ActionButton>}
                    {may && <ActionButton small onClick={() => print(d)}>{t('PDF')}</ActionButton>}
                    {may && (d.status === 'Draft' || d.status === 'Accepted') && <ActionButton small danger onClick={() => cancel(d)}>{t('Poništi')}</ActionButton>}
                  </div>
                ),
              },
            ]}
          />
        </div>
      ) : tab === 'obracun' ? (
        <div className="card">
          <div className="row pad">
            <TextInput type="date" label={t('Od')} value={range?.from ?? ''} onChange={(e) => setPeriod({ from: e.currentTarget.value, to: range?.to ?? '' })} />
            <TextInput type="date" label={t('Do')} value={range?.to ?? ''} onChange={(e) => setPeriod({ from: range?.from ?? '', to: e.currentTarget.value })} />
          </div>
          {!result.data ? (
            <PageState queries={[result]} />
          ) : (
            <>
              <DataTable<ExciseLine>
                rows={result.data.lines}
                rowKey={(_, i) => i}
                columns={[
                  { title: t('Proizvod'), render: (l) => <>{l.product}<span className="sub">{l.fiscalCode ?? t('bez stope')}</span></> },
                  { title: t('Izdato u promet, {unit}', { unit: UNIT[pack.unit] }), num: true, render: (l) => fmt(l.released, 1) },
                  { title: t('U odloženom plaćanju'), num: true, render: (l) => fmt(l.suspended, 1) },
                  { title: t('Stopa za 1000'), num: true, render: (l) => (l.rate == null ? '–' : money(l.rate)) },
                  { title: t('Akciza'), num: true, render: (l) => (l.duty == null ? '–' : money(l.duty)) },
                ]}
              />
              <p><strong>{t('Ukupno: {sum} {currency}', { sum: money(result.data.duty), currency: result.data.currency })}</strong></p>
              {result.data.receivedSuspendedL15 > 0 && <p className="muted">{t('Primljeno u odloženom plaćanju: {n} L15.', { n: fmt(result.data.receivedSuspendedL15) })}</p>}
              {result.data.warnings.length > 0 && <ul className="findings">{result.data.warnings.map((w) => <li key={w}><Pill tone="warn">{t('upozorenje')}</Pill> {w}</li>)}</ul>}
            </>
          )}
        </div>
      ) : (
        <div className="card">
          <p className="muted">{t('Stope i oznake unosi terminal. Nova stopa važi od svog datuma, a stara ostaje za ranije isporuke.')}</p>
          <DataTable<ExciseRate>
            rows={rates.data}
            rowKey={(r) => r.id}
            columns={[
              { title: t('Proizvod'), render: (r) => nm(L.products, r.productId) },
              { title: t('Poreska oznaka'), render: (r) => r.fiscalCode },
              { title: t('Iznos za 1000, {unit}', { unit: UNIT[pack.unit] }), num: true, render: (r) => money(r.ratePer1000) },
              { title: t('Važi od'), render: (r) => day(r.validFrom) },
              { title: '', render: (r) => may && <div className="row"><ActionButton small onClick={() => setRate(r)}>{t('Izmeni')}</ActionButton><ActionButton small danger onClick={() => run(() => api('DELETE', `/excise/rates/${r.id}`), t('Obrisano.'))}>{t('Obriši')}</ActionButton></div> },
            ]}
          />
        </div>
      )}
      {edit && pack && (
        <Modal opened onClose={() => setEdit(null)} size={760} title={`${pack.document} ${edit.number}`}>
          <FieldForm
            initial={edit}
            fields={[
              { k: 'officialNumber', label: t('Oznaka nadležnog organa'), hint: pack.numberHint ?? undefined, wide: true },
              { k: 'consignorNumber', label: t('Akcizni broj pošiljaoca'), hint: pack.operatorHint ?? undefined },
              { k: 'consigneeNumber', label: t('Akcizni broj primaoca') },
              { k: 'note', label: t('Napomena'), wide: true },
            ]}
            onSubmit={async (values) => { if (await run(() => api('PUT', `/excise/documents/${edit.id}`, values), t('Sačuvano.'))) setEdit(null) }}
          />
        </Modal>
      )}
      {receive && (
        <Modal opened onClose={() => setReceive(null)} size={640} title={t('Potvrda prijema {number}', { number: receive.number })}>
          <FieldForm
            initial={{ receivedL15: receive.receivedL15 ?? receive.quantityL15 }}
            fields={[{ k: 'receivedL15', label: t('Primljeno L15'), type: 'number', nullable: true }, { k: 'note', label: t('Napomena'), wide: true }]}
            submitLabel={t('Potvrdi')}
            onSubmit={async (values) => { if (await run(() => api('POST', `/excise/documents/${receive.id}/receive`, values), t('Prijem je potvrđen.'))) setReceive(null) }}
          />
        </Modal>
      )}
      {rate && (
        <Modal opened onClose={() => setRate(null)} size={640} title={t('Stopa akcize')}>
          <FieldForm
            initial={rate}
            fields={[
              { k: 'productId', label: t('Proizvod *'), type: 'select', required: true, options: () => L.products.map((p) => [p.id, p.name ?? '']) },
              { k: 'fiscalCode', label: t('Poreska oznaka *') },
              { k: 'ratePer1000', label: t('Iznos za 1000 *'), type: 'number' },
              { k: 'validFrom', label: t('Važi od *'), type: 'day' },
            ]}
            onSubmit={async (values) => { if (await run(() => api(rate.id ? 'PUT' : 'POST', '/excise/rates' + (rate.id ? `/${rate.id}` : ''), values), t('Sačuvano.'))) setRate(null) }}
          />
        </Modal>
      )}
    </>
  )
}
