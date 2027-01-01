import { useQuery } from '@tanstack/react-query'
import { NativeSelect, TextInput } from '@mantine/core'
import { useSearchParams } from 'react-router'
import { api } from '../../api/client'
import type { Report, ReportInfo } from '../../api/types'
import { DataTable } from '../../components/DataTable'
import { PageState } from '../../components/PageState'
import { language, t } from '../../i18n'
import { PageHeader } from '../../layout/PageHeader'
import { fmt } from '../../lib/format'
import { ofType, useLookups } from '../../lib/lookups'
import { terminalDateTime, terminalDay, useTerminal } from '../../lib/terminal'

type Cells = unknown[]
/** Izveštaji koji se sužavaju po kupcu i proizvodu. */
const FILTERED = ['loads', 'by-product', 'by-customer', 'planned', 'cancelled', 'quotas']

/** Izveštaji za period, na ekranu i u Excelu. Izbor je u adresi, pa se izveštaj može sačuvati ili poslati kolegi. */
export function ReportsPage() {
  const L = useLookups()
  const terminal = useTerminal()
  const zone = terminal.data?.timeZone
  const [params, setParams] = useSearchParams()
  const list = useQuery({ queryKey: ['reports'], queryFn: () => api<ReportInfo[]>('GET', '/reports') })
  const info = list.data?.find((r) => r.id === params.get('izvestaj')) ?? list.data?.[0]
  const from = params.get('od') ?? terminalDay(zone, -30)
  const to = params.get('do') ?? terminalDay(zone)
  const customerId = params.get('kupac') ?? ''
  const productId = params.get('proizvod') ?? ''
  const filtered = FILTERED.includes(info?.id ?? '')
  const query = new URLSearchParams({ from, to, ...(filtered && customerId ? { customerId } : {}), ...(filtered && productId ? { productId } : {}) })
  const report = useQuery({ queryKey: ['report', info?.id, query.toString()], queryFn: () => api<Report>('GET', `/reports/${info!.id}?${query}`), enabled: !!info && !!terminal.data })
  const set = (key: string, value: string) => {
    const next = new URLSearchParams(params)
    if (value) next.set(key, value)
    else next.delete(key)
    setParams(next)
  }
  const cell = (value: unknown, kind?: string) => (value === null || value === undefined ? '' : kind === 'Number' ? fmt(value as number, 2) : kind === 'Time' ? terminalDateTime(value as string) /* servis već šalje vreme po satu terminala */ : typeof value === 'boolean' ? (value ? t('da') : t('ne')) : String(value))
  const r = report.data
  const rows: { cells: Cells; total?: boolean }[] = r ? [...((r.rows ?? []) as Cells[]).map((cells) => ({ cells })), ...(r.totals && r.rows?.length ? [{ cells: r.totals as Cells, total: true }] : [])] : []
  return (
    <>
      <PageHeader title={t('Izveštaji')} />
      {!list.data || !info || !terminal.data ? (
        <PageState queries={[list, terminal]} />
      ) : (
        <>
          <div className="card">
            <div className="row" style={{ alignItems: 'flex-end' }}>
              <NativeSelect label={t('Izveštaj')} value={info.id} onChange={(e) => set('izvestaj', e.currentTarget.value)} data={list.data.map((x) => ({ value: x.id, label: x.title }))} />
              {info.hasPeriod && <TextInput type="date" label={t('Od')} value={from} onChange={(e) => e.currentTarget.value && set('od', e.currentTarget.value)} />}
              {info.hasPeriod && <TextInput type="date" label={t('Do (uključivo)')} value={to} onChange={(e) => e.currentTarget.value && set('do', e.currentTarget.value)} />}
              {filtered && <NativeSelect label={t('Kupac')} value={customerId} onChange={(e) => set('kupac', e.currentTarget.value)} data={[{ value: '', label: t('Svi') }, ...ofType(L, 'Customer').map((c) => ({ value: String(c.id), label: c.name ?? '' }))]} />}
              {filtered && <NativeSelect label={t('Proizvod')} value={productId} onChange={(e) => set('proizvod', e.currentTarget.value)} data={[{ value: '', label: t('Svi') }, ...L.products.map((p) => ({ value: String(p.id), label: p.name ?? '' }))]} />}
              <a className="download" href={`/api/reports/${info.id}?${query}&format=xlsx&lang=${language()}`}>{t('Preuzmi Excel')}</a>
            </div>
            <p className="muted" style={{ margin: '12px 0 0' }}>{info.description}</p>
          </div>
          {r && !report.isError ? (
            <div className="card">
              <DataTable
                rows={rows}
                rowKey={(_, i) => i}
                rowClass={(x) => (x.total ? 'total' : undefined)}
                columns={(r.columns ?? []).map((c, i) => ({ title: c.title ?? '', num: c.kind === 'Number', render: (x: (typeof rows)[number]) => (x.total && i === 0 && x.cells[0] == null ? t('Ukupno') : cell(x.cells[i], c.kind)) }))}
              />
            </div>
          ) : (
            <PageState queries={[{ data: undefined, error: report.error }]} />
          )}
        </>
      )}
    </>
  )
}
