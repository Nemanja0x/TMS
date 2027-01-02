import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Modal, NativeSelect, TextInput } from '@mantine/core'
import { useSearchParams } from 'react-router'
import { api } from '../../api/client'
import type { AiTask, BalanceDay, BalanceRule, BalanceTrend, DailyBalance, LossCause, MaterialBalance } from '../../api/types'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { FieldForm } from '../../components/FieldForm'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { TabBar } from '../../components/TabBar'
import { t } from '../../i18n'
import { PageHeader } from '../../layout/PageHeader'
import { BALANCE_STATUS, CAUSE, patternText, signed } from '../../lib/balance'
import { fmt } from '../../lib/format'
import { nm, useLookups } from '../../lib/lookups'
import { Cancelled, confirmAction } from '../../lib/prompts'
import { terminalDateTime, terminalDay, useTerminal } from '../../lib/terminal'
import { useRun } from '../../lib/useRun'
import { ASSISTANT } from '../../lib/assistant'
import { TaskCard } from '../assistant/TaskCard'

const TABS = [
  ['dan', t('Dan')],
  ['otvoreno', t('Čeka pregled')],
  ['pravila', t('Dozvoljene razlike')],
] as const
type Tab = (typeof TABS)[number][0]
const mark = (b: DailyBalance) => <Pill tone={BALANCE_STATUS[b.status][1]}>{BALANCE_STATUS[b.status][0]}</Pill>

/** Najveći uzrok razlike, bez ostatka; ako ga nema, razlika nema objašnjenja. */
const mainCause = (b: DailyBalance): string => {
  const part = [...(b.parts ?? [])].sort((x, y) => Math.abs(y.quantity) - Math.abs(x.quantity))[0]
  return part ? `${CAUSE[part.cause]} (${signed(part.quantity)} L)` : '–'
}

/** Dnevni bilans: šta je izmereno, šta je prošlo kroz rezervoar i zbog čega se to dvoje razlikuje. */
export function BalancePage() {
  const [params, setParams] = useSearchParams()
  const tab = (TABS.find(([k]) => k === params.get('strana'))?.[0] ?? 'dan') as Tab
  const terminal = useTerminal()
  const [chosen, setDay] = useState('')
  const day = chosen || terminalDay(terminal.data?.timeZone, -1)
  return (
    <>
      <PageHeader title={t('Dnevni bilans')} middle={<TabBar tabs={TABS} value={tab} onChange={(k) => setParams(k === 'dan' ? {} : { strana: k })} />}
        actions={tab === 'dan' && <TextInput type="date" aria-label={t('Dan')} value={day} max={terminalDay(terminal.data?.timeZone)} onChange={(e) => setDay(e.currentTarget.value)} />}
      />
      {!terminal.data ? <PageState queries={[terminal]} /> : tab === 'dan' ? <Day day={day} zone={terminal.data.timeZone} /> : tab === 'otvoreno' ? <Open zone={terminal.data.timeZone} /> : <Rules />}
    </>
  )
}

function Day({ day, zone }: { day: string; zone?: string | null }) {
  const L = useLookups()
  const run = useRun()
  const { can } = useAuth()
  const [openId, setOpen] = useState<number | null>(null)
  const query = useQuery({ queryKey: ['balance', 'day', day], queryFn: () => api<BalanceDay>('GET', `/balance?day=${day}`) })
  if (!query.data) return <PageState queries={[query]} />
  const past = day < terminalDay(zone)
  const opened = query.data.tanks.find((b) => b.tankId === openId)
  return (
    <>
      <div className="card">
        <div className="row">
          <h2>{query.data.closed ? t('Dan je zaključen') : past ? t('Dan nije zaključen') : t('Dan je u toku')}</h2>
          {past && can('stock.manage') && <ActionButton small onClick={() => run(() => api('POST', `/balance/close?day=${day}`), t('Bilans je izračunat.'))}>{query.data.closed ? t('Izračunaj ponovo') : t('Zaključi dan')}</ActionButton>}
        </div>
        <p className="muted">{t('Razlika je ono što je izmereno na kraju dana, umanjeno za ono što bi po prometu trebalo da bude. Minus je manjak.')}</p>
        <DataTable<MaterialBalance>
          rows={query.data.materials.filter((m) => m.opening || m.closing || m.in || m.out)}
          rowKey={(m) => m.materialId}
          columns={[
            { title: t('Roba'), render: (m) => m.material },
            { title: t('Početno stanje L15'), num: true, render: (m) => fmt(m.opening) },
            { title: t('Prijem L15'), num: true, render: (m) => fmt(m.in) },
            { title: t('Otprema L15'), num: true, render: (m) => fmt(m.out) },
            { title: t('Završno stanje L15'), num: true, render: (m) => fmt(m.closing) },
            { title: t('Razlika L15'), num: true, render: (m) => signed(m.difference) },
            { title: t('Dozvoljeno L15'), num: true, render: (m) => fmt(m.allowed) },
            { title: '', render: (m) => <>{m.exceeded && <Pill tone="bad">{t('Preko granice')}</Pill>} {m.unmeasured > 0 && <span className="muted">{t('bez merenja: {n}', { n: m.unmeasured })}</span>}</> },
          ]}
        />
      </div>
      <div className="card">
        <h2>{t('Po rezervoaru')}</h2>
        <DataTable<DailyBalance>
          rows={query.data.tanks}
          rowKey={(b) => b.tankId}
          columns={[
            { title: t('Rezervoar'), render: (b) => <button type="button" className="link" onClick={() => setOpen(b.tankId)}>{nm(L.tanks, b.tankId)}</button> },
            { title: t('Roba'), render: (b) => nm(L.materials, b.materialId) },
            { title: t('Početno stanje L15'), num: true, render: (b) => fmt(b.openingL) },
            { title: t('Ulaz L15'), num: true, render: (b) => fmt(b.receipts + b.returns + b.transferIn) },
            { title: t('Izlaz L15'), num: true, render: (b) => fmt(b.dispatches + b.transferOut) },
            { title: t('Završno stanje L15'), num: true, render: (b) => fmt(b.closingL) },
            { title: t('Razlika L15'), num: true, render: (b) => signed(b.difference) },
            { title: t('Stanje'), render: mark },
            { title: t('Najviše zbog'), render: mainCause },
          ]}
        />
      </div>
      {opened && <TankDay balance={opened} zone={zone} onClose={() => setOpen(null)} />}
    </>
  )
}

function Open({ zone }: { zone?: string | null }) {
  const L = useLookups()
  const [openId, setOpen] = useState<number | null>(null)
  const query = useQuery({ queryKey: ['balance', 'open'], queryFn: () => api<DailyBalance[]>('GET', '/balance/open') })
  if (!query.data) return <PageState queries={[query]} />
  const opened = query.data.find((b) => b.id === openId)
  return (
    <div className="card">
      <p className="muted">{t('Zaključeni dani kod kojih je razlika prešla dozvoljenu, a niko još nije upisao uzrok.')}</p>
      <DataTable<DailyBalance>
        rows={query.data}
        rowKey={(b) => b.id}
        columns={[
          { title: t('Dan'), render: (b) => <button type="button" className="link" onClick={() => setOpen(b.id)}>{b.day}</button> },
          { title: t('Rezervoar'), render: (b) => nm(L.tanks, b.tankId) },
          { title: t('Roba'), render: (b) => nm(L.materials, b.materialId) },
          { title: t('Razlika L15'), num: true, render: (b) => signed(b.difference) },
          { title: t('Dozvoljeno L15'), num: true, render: (b) => fmt(b.allowed) },
          { title: t('Najviše zbog'), render: mainCause },
        ]}
      />
      {opened && <TankDay balance={opened} zone={zone} onClose={() => setOpen(null)} />}
    </div>
  )
}

/** Jedan rezervoar u jednom danu: uzroci razlike, šta se ponavlja kroz dane i upis uzroka. */
function TankDay({ balance: b, zone, onClose }: { balance: DailyBalance; zone?: string | null; onClose: () => void }) {
  const L = useLookups()
  const run = useRun()
  const { can } = useAuth()
  const trend = useQuery({ queryKey: ['balance', 'trend', b.tankId], queryFn: () => api<BalanceTrend>('GET', `/balance/trend/${b.tankId}?days=30`) })
  const [explaining, setExplaining] = useState<number | null>(null)
  const explain = async () => setExplaining((await run(() => api<AiTask>('POST', '/assistant/tasks', { kind: 'Loss', subjectId: b.id })))?.id ?? null)
  const reviewable = b.id > 0 && b.status !== 'NoMeasurement' && can('stock.manage')
  return (
    <Modal opened onClose={onClose} size={980} title={<>{t('{tank}, {day}', { tank: nm(L.tanks, b.tankId), day: b.day })} {mark(b)}</>}>
      {b.difference == null ? (
        <p>{t('Za ovaj dan nema merenja na početku ili na kraju, pa bilans ne može da se izračuna.')}</p>
      ) : (
        <>
          <p>
            {t('Izmereno {from}: {opening} L. Izmereno {to}: {closing} L. Ušlo {in} L, izašlo {out} L.', {
              from: terminalDateTime(b.openingUtc, zone), opening: fmt(b.openingL), to: terminalDateTime(b.closingUtc, zone), closing: fmt(b.closingL), in: fmt(b.receipts + b.returns + b.transferIn), out: fmt(b.dispatches + b.transferOut),
            })}
          </p>
          <p><strong>{t('Razlika {difference} L, dozvoljeno {allowed} L.', { difference: signed(b.difference, 1), allowed: fmt(b.allowed) })}</strong></p>
          <DataTable
            rows={b.parts ?? []}
            rowKey={(_, i) => i}
            columns={[
              { title: t('Zbog čega'), render: (p) => CAUSE[p.cause] },
              { title: t('Na šta se odnosi'), render: (p) => p.reference ?? '–' },
              { title: t('Litara'), num: true, render: (p) => signed(p.quantity, 1) },
            ]}
          />
        </>
      )}
      {b.id > 0 && b.difference != null && can(ASSISTANT) && (explaining === null ? <ActionButton small onClick={explain}>{t('Objasni razliku')}</ActionButton> : <TaskCard id={explaining} title={t('Objašnjenje razlike')} />)}
      <h3>{t('Poslednjih 30 dana')}</h3>
      {trend.data ? <Trend trend={trend.data} /> : <PageState queries={[trend]} />}
      {b.reviewedBy && <p className="notice-line">{t('Pregledao {name}: {cause}. {note}', { name: b.reviewedBy, cause: b.reviewCause ? CAUSE[b.reviewCause] : '', note: b.reviewNote ?? '' })}</p>}
      {reviewable && (
        <>
          <h3>{t('Uzrok')}</h3>
          <FieldForm
            initial={{ cause: b.reviewCause ?? [...(b.parts ?? [])].sort((x, y) => Math.abs(y.quantity) - Math.abs(x.quantity))[0]?.cause ?? 'Unexplained', note: b.reviewNote }}
            fields={[
              { k: 'cause', label: t('Uzrok razlike'), type: 'select', raw: true, required: true, options: () => (Object.keys(CAUSE) as LossCause[]).map((c) => [c, CAUSE[c]]) },
              { k: 'note', label: t('Šta je provereno'), wide: true },
            ]}
            submitLabel={t('Zaključi pregled')}
            onSubmit={async (values) => { if (await run(() => api('POST', `/balance/${b.id}/review`, values), t('Pregled je upisan.'))) onClose() }}
          />
        </>
      )}
    </Modal>
  )
}

function Trend({ trend }: { trend: BalanceTrend }) {
  const days = trend.days.filter((d) => d.difference != null)
  if (days.length === 0) return <p className="muted">{t('Još nema zaključenih dana sa merenjem.')}</p>
  const max = Math.max(1, ...days.map((d) => Math.max(Math.abs(d.difference!), d.allowed)))
  const step = 640 / days.length
  const y = (v: number) => 60 - (v / max) * 52
  return (
    <>
      <svg viewBox="0 0 640 120" width="100%" role="img" aria-label={t('Razlika po danima')}>
        <line x1="0" x2="640" y1="60" y2="60" stroke="currentColor" strokeOpacity="0.35" />
        {days.map((d, i) => (
          <g key={d.day}>
            <title>{`${d.day}: ${signed(d.difference, 1)} L (±${fmt(d.allowed)} L)`}</title>
            <rect x={i * step + 1} width={Math.max(1, step - 2)} y={y(d.allowed)} height={y(-d.allowed) - y(d.allowed)} fill="currentColor" fillOpacity="0.07" />
            <rect x={i * step + step * 0.25} width={Math.min(18, step * 0.5)} y={Math.min(60, y(d.difference!))} height={Math.max(1, Math.abs(y(d.difference!) - 60))} className={Math.abs(d.difference!) > d.allowed ? 'bar-bad' : 'bar-ok'} />
          </g>
        ))}
      </svg>
      <p>
        {t('Ukupno {total} L za {n} dana.', { total: signed(trend.total), n: days.length })}{' '}
        {Math.abs(trend.streak) >= 5 && t('Poslednjih {n} dana razlika ide na istu stranu.', { n: Math.abs(trend.streak) })}{' '}
        {trend.litersPerDegree != null && <span className="muted">{t('Greška od 1 °C u temperaturi vredi oko {l} L.', { l: fmt(trend.litersPerDegree) })}</span>}
      </p>
      {trend.patterns.length > 0 && <p className="notice-line">{patternText(trend.patterns[0])}</p>}
    </>
  )
}

function Rules() {
  const L = useLookups()
  const run = useRun()
  const { can } = useAuth()
  const manage = can('stock.manage')
  const rules = useQuery({ queryKey: ['balance', 'rules'], queryFn: () => api<BalanceRule[]>('GET', '/balance/rules') })
  const [editing, setEditing] = useState<Partial<BalanceRule> | null>(null)
  const [scope, setScope] = useState('all')
  if (!rules.data) return <PageState queries={[rules]} />
  const open = (r: Partial<BalanceRule>) => {
    setScope(r.tankId ? 'tank' : r.materialId ? 'material' : 'all')
    setEditing(r)
  }
  return (
    <div className="card">
      <div className="row">
        <h2>{t('Dozvoljene razlike')}</h2>
        {manage && <ActionButton small primary onClick={() => open({ allowanceL: 300, allowancePercent: 0.2, standingLossPermille: 0, fillingLossPermille: 0 })}>{t('Novo pravilo')}</ActionButton>}
      </div>
      <p className="muted">{t('Važi najuže pravilo: za rezervoar, pa za robu, pa opšte. Bez ijednog pravila dozvoljeno je 300 L i još 0,2 % dnevnog prometa.')}</p>
      <DataTable<BalanceRule>
        rows={rules.data}
        rowKey={(r) => r.id}
        columns={[
          { title: t('Važi za'), render: (r) => (r.tankId ? nm(L.tanks, r.tankId) : r.materialId ? nm(L.materials, r.materialId) : t('sve rezervoare')) },
          { title: t('Stalno L'), num: true, render: (r) => fmt(r.allowanceL) },
          { title: t('Od prometa %'), num: true, render: (r) => fmt(r.allowancePercent, 3) },
          { title: t('Isparenje ‰ mesečno'), num: true, render: (r) => fmt(r.standingLossPermille, 3) },
          { title: t('Isparenje pri punjenju ‰'), num: true, render: (r) => fmt(r.fillingLossPermille, 3) },
          { title: t('Napomena'), render: (r) => r.note ?? '' },
          {
            title: '',
            render: (r) =>
              manage && (
                <div className="row">
                  <ActionButton small onClick={() => open(r)}>{t('Izmeni')}</ActionButton>
                  <ActionButton small danger onClick={() => run(async () => { if (!(await confirmAction(t('Obrisati zapis?')))) throw new Cancelled(); return api('DELETE', `/balance/rules/${r.id}`) }, t('Obrisano.'))}>{t('Obriši')}</ActionButton>
                </div>
              ),
          },
        ]}
      />
      {editing && (
        <Modal opened onClose={() => setEditing(null)} size={760} title={editing.id ? t('Pravilo') : t('Novo pravilo')}>
          <NativeSelect label={t('Važi za')} value={scope} onChange={(e) => setScope(e.currentTarget.value)} data={[{ value: 'all', label: t('sve rezervoare') }, { value: 'material', label: t('jednu robu') }, { value: 'tank', label: t('jedan rezervoar') }]} />
          <FieldForm
            key={scope}
            initial={editing}
            fields={[
              ...(scope === 'tank' ? [{ k: 'tankId', label: t('Rezervoar'), type: 'select' as const, required: true, options: () => L.tanks.map((x) => [x.id, x.name ?? ''] as [number, string]) }] : []),
              ...(scope === 'material' ? [{ k: 'materialId', label: t('Roba'), type: 'select' as const, required: true, options: () => L.materials.map((x) => [x.id, x.name ?? ''] as [number, string]) }] : []),
              { k: 'allowanceL', label: t('Stalno dozvoljeno, L'), hint: t('Koliko merač nivoa sme da pogreši.'), type: 'number' },
              { k: 'allowancePercent', label: t('Još % dnevnog prometa'), type: 'number' },
              { k: 'standingLossPermille', label: t('Isparenje mirne robe, ‰ mesečno'), type: 'number' },
              { k: 'fillingLossPermille', label: t('Isparenje pri punjenju, ‰ primljenog'), type: 'number' },
              { k: 'note', label: t('Napomena'), wide: true },
            ]}
            onSubmit={async (values) => {
              const body = { ...values, tankId: scope === 'tank' ? values.tankId : null, materialId: scope === 'material' ? values.materialId : null }
              if (await run(() => api(editing.id ? 'PUT' : 'POST', '/balance/rules' + (editing.id ? `/${editing.id}` : ''), body), t('Sačuvano.'))) setEditing(null)
            }}
          />
        </Modal>
      )}
    </div>
  )
}
