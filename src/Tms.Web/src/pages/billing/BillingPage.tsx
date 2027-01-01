import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Button, Modal, NativeSelect, Table, TextInput } from '@mantine/core'
import { api } from '../../api/client'
import type { ServiceContract, ServiceKind, ServicePrice, ServiceStatement, StatementCheck } from '../../api/types'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { FieldForm } from '../../components/FieldForm'
import type { Values } from '../../components/fields'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { StatementView } from '../../components/StatementView'
import { language, t } from '../../i18n'
import { PageHeader } from '../../layout/PageHeader'
import { money } from '../../lib/format'
import { nm, useLookups } from '../../lib/lookups'
import { notifyError, notifyOk } from '../../lib/notify'
import { ask, Cancelled, confirmAction } from '../../lib/prompts'
import { SERVICE } from '../../lib/services'
import { terminalDateTime, terminalDay, useTerminal } from '../../lib/terminal'
import { useRun } from '../../lib/useRun'

const month = (day: string) => day.slice(0, 7)
/** Prethodni mesec: za njega se obračun najčešće izdaje. */
const lastMonth = (today: string) => {
  const d = new Date(today.slice(0, 7) + '-01T00:00:00Z')
  d.setUTCMonth(d.getUTCMonth() - 1)
  return d.toISOString().slice(0, 7)
}

/** Ugovori sa cenama usluga i mesečni obračuni vlasnicima robe. */
export function BillingPage() {
  const terminal = useTerminal()
  if (!terminal.data) return <><PageHeader title={t('Obračun usluga')} /><PageState queries={[terminal]} /></>
  return <Billing zone={terminal.data.timeZone} />
}

function Billing({ zone }: { zone?: string | null }) {
  const L = useLookups()
  const run = useRun()
  const contracts = useQuery({ queryKey: ['billing', 'contracts'], queryFn: () => api<ServiceContract[]>('GET', '/billing/contracts') })
  const statements = useQuery({ queryKey: ['billing', 'statements'], queryFn: () => api<ServiceStatement[]>('GET', '/billing/statements') })
  const [editing, setEditing] = useState<Partial<ServiceContract> | null>(null)
  const [shown, setShown] = useState<ServiceStatement | null>(null)
  const [chosen, setChosen] = useState('')
  const [period, setPeriod] = useState(() => lastMonth(terminalDay(zone)))
  const contractId = chosen || String(contracts.data?.[0]?.id ?? '')
  const [year, number] = period.split('-').map(Number)
  const preview = useQuery({ queryKey: ['billing', 'preview', contractId, period], queryFn: () => api<ServiceStatement>('GET', `/billing/preview?contractId=${contractId}&year=${year}&month=${number}`), enabled: !!contractId && !!period })
  const header = <PageHeader title={t('Obračun usluga')} actions={<Button variant="filled" onClick={() => setEditing({ active: true, taxPercent: 0, validFrom: terminalDay(zone), prices: [] })}>{t('+ Ugovor')}</Button>} />
  if (!contracts.data || !statements.data) return <>{header}<PageState queries={[contracts, statements]} /></>
  const material = (id: number) => nm(L.materials, id)
  const ended = period < month(terminalDay(zone))
  const issue = () => run(() => api<ServiceStatement>('POST', '/billing/statements', { contractId: Number(contractId), year, month: number }), (s) => t('Izdat je obračun {number}.', { number: s.number }))
  const cancel = (s: ServiceStatement) =>
    run(async () => {
      const reason = await ask(t('Razlog poništavanja obračuna {number}', { number: s.number }))
      if (reason === null) throw new Cancelled()
      return api('POST', `/billing/statements/${s.id}/cancel`, { reason })
    }, t('Obračun je poništen.'))
  const check = async (s: ServiceStatement) => {
    const c = await run(() => api<StatementCheck>('GET', `/billing/statements/${s.id}/check`))
    if (c?.same) notifyOk(t('Zapisi se od izdavanja nisu menjali.'))
    else if (c) notifyError(new Error(t('Zapisi su menjani posle izdavanja: sada bi bilo {now} umesto {then}.', { now: money(c.currentNet), then: money(c.issuedNet) })))
  }
  return (
    <>
      {header}
      {contracts.data.length > 0 && (
        <div className="card">
          <h2>{t('Obračun za mesec')}</h2>
          <div className="row" style={{ alignItems: 'flex-end', marginBottom: 12 }}>
            <NativeSelect label={t('Ugovor')} value={contractId} onChange={(e) => setChosen(e.currentTarget.value)} data={contracts.data.map((c) => ({ value: String(c.id), label: `${c.number} · ${nm(L.companies, c.customerId)}` }))} />
            <TextInput type="month" label={t('Mesec')} value={period} onChange={(e) => e.currentTarget.value && setPeriod(e.currentTarget.value)} />
          </div>
          {preview.data && !preview.isError ? (
            <>
              <StatementView statement={preview.data} material={material} />
              <div className="row" style={{ marginTop: 12 }}>
                {ended ? <ActionButton primary onClick={issue}>{t('Izdaj obračun')}</ActionButton> : <span className="muted">{t('Mesec još traje: ovo je stanje do sada. Obračun se izdaje kada se mesec završi.')}</span>}
              </div>
            </>
          ) : <PageState queries={[preview]} />}
        </div>
      )}
      <div className="card">
        <h2>{t('Izdati obračuni')}</h2>
        <DataTable<ServiceStatement>
          rows={statements.data}
          rowKey={(s) => s.id}
          rowClass={(s) => (s.status === 'Cancelled' ? 'dim' : undefined)}
          columns={[
            { title: t('Broj'), render: (s) => <button type="button" className="link" onClick={() => setShown(s)}>{s.number}</button> },
            { title: t('Vlasnik robe'), render: (s) => <>{nm(L.companies, s.customerId)}<span className="sub">{s.contractNumber}</span></> },
            { title: t('Period'), render: (s) => `${s.periodFrom} – ${s.periodTo}` },
            { title: t('Bez poreza'), num: true, render: (s) => `${money(s.net)} ${s.currency}` },
            { title: t('Za naplatu'), num: true, render: (s) => `${money(s.total)} ${s.currency}` },
            { title: t('Izdat'), render: (s) => <>{terminalDateTime(s.issuedUtc, zone)}<span className="sub">{s.issuedBy}</span></> },
            { title: t('Stanje'), render: (s) => (s.status === 'Cancelled' ? <><Pill tone="bad">{t('Poništeno')}</Pill><span className="sub">{s.cancelReason}</span></> : <Pill tone="ok">{t('Izdat')}</Pill>) },
            {
              title: '',
              render: (s) => (
                <div className="row">
                  <a className="download" href={`/api/billing/statements/${s.id}/xlsx?lang=${language()}`}>{t('Excel')}</a>
                  {s.status === 'Issued' && <ActionButton small onClick={() => check(s)}>{t('Proveri')}</ActionButton>}
                  {s.status === 'Issued' && <ActionButton small danger onClick={() => cancel(s)}>{t('Poništi')}</ActionButton>}
                </div>
              ),
            },
          ]}
        />
      </div>
      <div className="card">
        <h2>{t('Ugovori')}</h2>
        <DataTable<ServiceContract>
          rows={contracts.data}
          rowKey={(c) => c.id}
          rowClass={(c) => (c.active ? undefined : 'dim')}
          columns={[
            { title: t('Broj'), render: (c) => c.number },
            { title: t('Vlasnik robe'), render: (c) => nm(L.companies, c.customerId) },
            { title: t('Važi'), render: (c) => `${c.validFrom} – ${c.validTo ?? '…'}` },
            { title: t('Usluge'), render: (c) => [...new Set(c.prices.map((p) => SERVICE[p.service][0]))].join(', ') },
            {
              title: '',
              render: (c) => (
                <div className="row">
                  <ActionButton small onClick={() => setEditing(c)}>{t('Izmeni')}</ActionButton>
                  <ActionButton small danger onClick={() => run(async () => { if (!(await confirmAction(t('Obrisati zapis?')))) throw new Cancelled(); return api('DELETE', `/billing/contracts/${c.id}`) }, t('Obrisano.'))}>{t('Obriši')}</ActionButton>
                </div>
              ),
            },
          ]}
        />
      </div>
      {editing && <ContractModal contract={editing} onClose={() => setEditing(null)} />}
      {shown && (
        <Modal opened onClose={() => setShown(null)} size={1000} title={t('Obračun {number}', { number: shown.number })}>
          <StatementView statement={shown} material={material} />
        </Modal>
      )}
    </>
  )
}

type PriceRow = { service: ServiceKind; materialId: string; price: string; allowance: string; tiers: string }
const toRow = (p: ServicePrice): PriceRow => ({ service: p.service, materialId: p.materialId ? String(p.materialId) : '', price: String(p.price), allowance: p.allowance ? String(p.allowance) : '', tiers: p.tiers.map((x) => `${x.from}: ${x.price}`).join('; ') })
const decimal = (text: string) => {
  const n = text.trim() === '' ? 0 : Number(text.replace(',', '.'))
  if (Number.isNaN(n)) throw new Error(t('„{text}" nije broj.', { text }))
  return n
}
const fromRow = (r: PriceRow) => ({
  service: r.service,
  materialId: r.materialId ? Number(r.materialId) : null,
  price: decimal(r.price),
  allowance: decimal(r.allowance),
  tiers: r.tiers.split(';').filter((x) => x.trim()).map((x) => {
    const [from, price, rest] = x.split(':')
    if (price === undefined || !price.trim() || rest !== undefined) throw new Error(t('Cena po količini se piše kao „500: 5.8", a više njih se odvaja tačkom i zarezom.'))
    return { from: decimal(from), price: decimal(price) }
  }),
})
/** Šta znači slobodna količina kod usluga koje je koriste. */
const ALLOWANCE: Partial<Record<ServiceKind, string>> = { Waiting: t('slobodnih sati'), MinimumThroughput: t('m3 mesečno') }

function ContractModal({ contract, onClose }: { contract: Partial<ServiceContract>; onClose: () => void }) {
  const L = useLookups()
  const run = useRun()
  const [rows, setRows] = useState<PriceRow[]>(() => (contract.prices ?? []).map(toRow))
  const update = (i: number, change: Partial<PriceRow>) => setRows(rows.map((r, n) => (n === i ? { ...r, ...change } : r)))
  const save = async (values: Values) => {
    if (await run(async () => api(contract.id ? 'PUT' : 'POST', '/billing/contracts' + (contract.id ? '/' + contract.id : ''), { ...values, customerId: values.customerId ?? 0, prices: rows.map(fromRow) }), t('Sačuvano.'))) onClose()
  }
  return (
    <Modal opened onClose={onClose} size={1280} title={contract.id ? t('Ugovor {number}', { number: contract.number ?? '' }) : t('Nov ugovor')}>
      <FieldForm
        initial={contract}
        fields={[
          { k: 'number', label: t('Broj ugovora *') },
          { k: 'customerId', label: t('Vlasnik robe *'), type: 'select', options: () => L.companies.map((c) => [c.id, c.name]) },
          { k: 'validFrom', label: t('Važi od *'), type: 'day' },
          { k: 'validTo', label: t('Važi do'), type: 'day' },
          { k: 'taxPercent', label: t('Porez %'), type: 'number' },
          { k: 'active', label: t('Aktivan'), type: 'check' },
          { k: 'note', label: t('Napomena'), wide: true },
        ]}
        onSubmit={save}
      >
        <h2>{t('Cene usluga')}</h2>
        <div className="scroll">
          <Table className="data" verticalSpacing={7} horizontalSpacing={10}>
            <Table.Thead>
              <Table.Tr>
                <Table.Th>{t('Usluga')}</Table.Th>
                <Table.Th>{t('Materijal')}</Table.Th>
                <Table.Th>{t('Cena')}</Table.Th>
                <Table.Th>{t('Slobodno / ugovoreno')}</Table.Th>
                <Table.Th>{t('Druge cene po količini')}</Table.Th>
                <Table.Th />
              </Table.Tr>
            </Table.Thead>
            <Table.Tbody>
              {rows.map((r, i) => (
                <Table.Tr key={i}>
                  <Table.Td><NativeSelect aria-label={t('Usluga')} value={r.service} onChange={(e) => update(i, { service: e.currentTarget.value as ServiceKind })} data={Object.entries(SERVICE).map(([value, [label, unit]]) => ({ value, label: `${label} (${unit})` }))} /></Table.Td>
                  <Table.Td><NativeSelect aria-label={t('Materijal')} value={r.materialId} onChange={(e) => update(i, { materialId: e.currentTarget.value })} data={[{ value: '', label: t('svi') }, ...L.materials.map((m) => ({ value: String(m.id), label: m.name }))]} /></Table.Td>
                  <Table.Td><TextInput aria-label={t('Cena')} value={r.price} onChange={(e) => update(i, { price: e.currentTarget.value })} /></Table.Td>
                  <Table.Td>{ALLOWANCE[r.service] ? <TextInput aria-label={t('Slobodno / ugovoreno')} placeholder={ALLOWANCE[r.service]} value={r.allowance} onChange={(e) => update(i, { allowance: e.currentTarget.value })} /> : '–'}</Table.Td>
                  <Table.Td><TextInput aria-label={t('Druge cene po količini')} placeholder="500: 5.8" value={r.tiers} onChange={(e) => update(i, { tiers: e.currentTarget.value })} /></Table.Td>
                  <Table.Td><Button size="compact-sm" aria-label={t('Ukloni red')} onClick={() => setRows(rows.filter((_, n) => n !== i))}>×</Button></Table.Td>
                </Table.Tr>
              ))}
            </Table.Tbody>
          </Table>
        </div>
        <Button size="compact-sm" mt={8} onClick={() => setRows([...rows, { service: 'Throughput', materialId: '', price: '', allowance: '', tiers: '' }])}>{t('+ Cena')}</Button>
      </FieldForm>
    </Modal>
  )
}
