import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Button, Modal, NativeSelect, TextInput } from '@mantine/core'
import { useSearchParams } from 'react-router'
import { api } from '../../api/client'
import type { DifferenceShare, OwnerBalance, OwnershipTransfer, OwnerStock, OwnerTankStock } from '../../api/types'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { BalanceTable } from '../../components/BalanceTable'
import { DataTable } from '../../components/DataTable'
import { FieldForm } from '../../components/FieldForm'
import type { Values } from '../../components/fields'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { language, t } from '../../i18n'
import { PageHeader } from '../../layout/PageHeader'
import { fmt } from '../../lib/format'
import { nm, useLookups } from '../../lib/lookups'
import { terminalDateTime, terminalDay, useTerminal } from '../../lib/terminal'
import { useRun } from '../../lib/useRun'

/** Čija je roba na terminalu: stanje, promet, prenos vlasništva i podela razlike merenja na vlasnike. */
export function OwnersPage() {
  const L = useLookups()
  const { can } = useAuth()
  const terminal = useTerminal()
  const zone = terminal.data?.timeZone
  const [params, setParams] = useSearchParams()
  const from = params.get('od') ?? terminalDay(zone, -30)
  const to = params.get('do') ?? terminalDay(zone)
  const stock = useQuery({ queryKey: ['owners', 'stock'], queryFn: () => api<OwnerStock[]>('GET', '/owners/stock') })
  const tanks = useQuery({ queryKey: ['owners', 'tanks'], queryFn: () => api<OwnerTankStock[]>('GET', '/owners/tanks') })
  const balance = useQuery({ queryKey: ['owners', 'balance', from, to], queryFn: () => api<OwnerBalance[]>('GET', `/owners/balance?from=${from}&to=${to}`), enabled: !!terminal.data })
  const transfers = useQuery({ queryKey: ['owners', 'transfers'], queryFn: () => api<OwnershipTransfer[]>('GET', '/owners/transfers') })
  const [open, setOpen] = useState<'transfer' | 'difference' | null>(null)
  const manage = can('stock.manage')
  const header = (
    <PageHeader
      title={t('Roba po vlasniku')}
      actions={
        manage && (
          <>
            <Button variant="filled" onClick={() => setOpen('transfer')}>{t('Prenos vlasništva')}</Button>
            <Button onClick={() => setOpen('difference')}>{t('Podeli razliku')}</Button>
          </>
        )
      }
    />
  )
  if (!stock.data || !tanks.data || !transfers.data || !terminal.data) return <>{header}<PageState queries={[stock, tanks, transfers, terminal]} /></>
  const set = (key: string, value: string) => {
    if (!value) return
    const next = new URLSearchParams(params)
    next.set(key, value)
    setParams(next)
  }
  return (
    <>
      {header}
      <div className="card">
        <h2>{t('Stanje robe')}</h2>
        <DataTable<OwnerStock>
          rows={stock.data}
          rowKey={(s) => `${s.ownerId}-${s.materialId}`}
          columns={[
            { title: t('Vlasnik'), render: (s) => s.owner },
            { title: t('Materijal'), render: (s) => s.material },
            { title: t('Rezervoari'), render: (s) => tanks.data.filter((x) => x.ownerId === s.ownerId && x.materialId === s.materialId).map((x) => (x.commingled ? `${x.tank} (${fmt(x.sharePercent, 1)} %)` : x.tank)).join(', ') },
            { title: t('Na stanju L15'), num: true, render: (s) => fmt(s.quantity) },
            { title: t('Rezervisano L15'), num: true, render: (s) => fmt(s.reserved) },
            { title: t('Slobodno L15'), num: true, render: (s) => <Pill tone={s.available < 0 ? 'bad' : 'ok'}>{fmt(s.available)}</Pill> },
          ]}
        />
        <p className="muted" style={{ margin: '12px 0 0' }}>{t('Procenat uz rezervoar je udeo vlasnika u zajedničkom rezervoaru. Rezervisano je ono što čeka utovar po nalozima u redu.')}</p>
      </div>
      <div className="card">
        <h2>{t('Promet L15')}</h2>
        <div className="row" style={{ alignItems: 'flex-end', marginBottom: 12 }}>
          <TextInput type="date" label={t('Od')} value={from} onChange={(e) => set('od', e.currentTarget.value)} />
          <TextInput type="date" label={t('Do (uključivo)')} value={to} onChange={(e) => set('do', e.currentTarget.value)} />
          <a className="download" href={`/api/reports/owners?from=${from}&to=${to}&format=xlsx&lang=${language()}`}>{t('Preuzmi Excel')}</a>
        </div>
        {balance.data && !balance.isError ? <BalanceTable rows={balance.data} owners /> : <PageState queries={[balance]} />}
      </div>
      <div className="card">
        <h2>{t('Prenosi vlasništva')}</h2>
        <DataTable<OwnershipTransfer>
          rows={transfers.data}
          rowKey={(x) => x.id}
          columns={[
            { title: t('Vreme'), render: (x) => terminalDateTime(x.atUtc, zone) },
            { title: t('Broj'), render: (x) => x.number },
            { title: t('Predaje'), render: (x) => nm(L.companies, x.fromOwnerId) },
            { title: t('Prima'), render: (x) => nm(L.companies, x.toOwnerId) },
            { title: t('Rezervoar'), render: (x) => nm(L.tanks, x.tankId) },
            { title: t('Materijal'), render: (x) => nm(L.materials, x.materialId) },
            { title: t('Količina L15'), num: true, render: (x) => fmt(x.quantity) },
            { title: t('Po dokumentu'), render: (x) => <>{x.reference ?? '–'}<span className="sub">{x.note}</span></> },
          ]}
        />
      </div>
      {open === 'transfer' && <TransferModal onClose={() => setOpen(null)} />}
      {open === 'difference' && <DifferenceModal onClose={() => setOpen(null)} />}
    </>
  )
}

function TransferModal({ onClose }: { onClose: () => void }) {
  const L = useLookups()
  const run = useRun()
  const companies = () => L.companies.map((c): [number, string] => [c.id, c.name])
  const save = async (values: Values) => {
    const body = { ...values, fromOwnerId: values.fromOwnerId ?? 0, toOwnerId: values.toOwnerId ?? 0, tankId: values.tankId ?? 0 }
    if (await run(() => api<OwnershipTransfer>('POST', '/owners/transfers', body), (x) => t('Prenos {number} je proknjižen.', { number: x.number }))) onClose()
  }
  return (
    <Modal opened onClose={onClose} size={900} title={t('Prenos vlasništva')}>
      <p className="muted">{t('Roba ostaje u rezervoaru, menja se samo čija je.')}</p>
      <FieldForm
        initial={{}}
        submitLabel={t('Proknjiži')}
        fields={[
          { k: 'fromOwnerId', label: t('Predaje *'), type: 'select', options: companies },
          { k: 'toOwnerId', label: t('Prima *'), type: 'select', options: companies },
          { k: 'tankId', label: t('Rezervoar *'), type: 'select', options: () => L.tanks.map((x) => [x.id, `${x.name} · ${nm(L.materials, x.materialId)}`]) },
          { k: 'quantity', label: t('Količina L15 *'), type: 'number' },
          { k: 'reference', label: t('Broj dokumenta') },
          { k: 'note', label: t('Napomena') },
        ]}
        onSubmit={save}
      />
    </Modal>
  )
}

function DifferenceModal({ onClose }: { onClose: () => void }) {
  const L = useLookups()
  const run = useRun()
  const [tankId, setTankId] = useState(String(L.tanks[0]?.id ?? ''))
  const [text, setText] = useState('')
  const [note, setNote] = useState('')
  const quantity = Number(text.replace(',', '.'))
  const valid = !!quantity && !!tankId
  const shares = useQuery({ queryKey: ['owners', 'difference', tankId, quantity], queryFn: () => api<DifferenceShare[]>('GET', `/owners/difference?tankId=${tankId}&quantity=${quantity}`), enabled: valid })
  const book = async () => {
    if (await run(() => api('POST', '/owners/difference', { tankId: Number(tankId), quantity, note: note || null }), t('Razlika je proknjižena.'))) onClose()
  }
  return (
    <Modal opened onClose={onClose} size={800} title={t('Podeli razliku na vlasnike')}>
      <p className="muted">{t('Razlika između izmerenog i knjiženog stanja deli se srazmerno tome koliko ko ima u rezervoaru. Manjak unesite sa minusom.')}</p>
      <div className="row" style={{ alignItems: 'flex-end', marginBottom: 12 }}>
        <NativeSelect label={t('Rezervoar')} value={tankId} onChange={(e) => setTankId(e.currentTarget.value)} data={L.tanks.map((x) => ({ value: String(x.id), label: x.name }))} />
        <TextInput label={t('Razlika L15')} value={text} onChange={(e) => setText(e.currentTarget.value)} />
        <TextInput label={t('Napomena')} value={note} onChange={(e) => setNote(e.currentTarget.value)} />
      </div>
      {valid && (shares.data && !shares.isError ? (
        <>
          <DataTable<DifferenceShare>
            rows={shares.data}
            rowKey={(s) => s.ownerId}
            columns={[
              { title: t('Vlasnik'), render: (s) => s.owner },
              { title: t('Na stanju L15'), num: true, render: (s) => fmt(s.stock) },
              { title: t('Deo razlike L15'), num: true, render: (s) => fmt(s.quantity, 1) },
            ]}
          />
          <div className="row" style={{ marginTop: 12 }}><ActionButton primary onClick={book}>{t('Proknjiži')}</ActionButton></div>
        </>
      ) : <PageState queries={[shares]} />)}
    </Modal>
  )
}
