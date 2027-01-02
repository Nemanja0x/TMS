import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Link, useSearchParams } from 'react-router'
import { Checkbox, FileButton, Button, Group, MultiSelect, NumberInput, Select, Stack, TextInput } from '@mantine/core'
import { api } from '../../api/client'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { TabBar } from '../../components/TabBar'
import { t } from '../../i18n'
import { PageHeader } from '../../layout/PageHeader'
import { dt, type Tone } from '../../lib/format'
import { Cancelled, confirmAction } from '../../lib/prompts'
import { useRun } from '../../lib/useRun'
import type { ChainCheck, CompanyIdentity, Finding, SecurityOverview, SecuritySettings, SettingsView } from './types'

type Tab = 'stanje' | 'podesavanja' | 'firma' | 'istorija'
const LEVEL: Record<Finding['level'], [string, Tone]> = { High: [t('važno'), 'bad'], Medium: [t('srednje'), 'warn'], Low: [t('preporuka'), 'info'] }

/** Stanje bezbednosti i podešavanja koja ga menjaju. */
export function SecurityPage() {
  const { can } = useAuth()
  const [params, setParams] = useSearchParams()
  const tab = (params.get('deo') as Tab | null) ?? 'stanje'
  return (
    <>
      <PageHeader title={t('Bezbednost')} middle={<TabBar<Tab> tabs={[['stanje', t('Stanje')], ['podesavanja', t('Podešavanja')], ...(can('users.manage') ? ([['firma', t('Nalozi firme')]] as const) : []), ['istorija', t('Provera istorije')]]} value={tab} onChange={(deo) => setParams({ deo })} />} />
      {tab === 'stanje' && <Overview />}
      {tab === 'podesavanja' && <Settings />}
      {tab === 'firma' && <Identities />}
      {tab === 'istorija' && <Chain />}
    </>
  )
}

function Overview() {
  const data = useQuery({ queryKey: ['security'], queryFn: () => api<SecurityOverview>('GET', '/security') })
  if (!data.data) return <PageState queries={[data]} />
  const v = data.data
  return (
    <div className="card">
      <dl className="facts">
        <div><dt>{t('Druga potvrda')}</dt><dd>{t('{with} od {all} naloga', { with: v.withSecondFactor, all: v.users })}</dd></div>
        <div><dt>{t('Prijava nalogom firme')}</dt><dd>{v.companySignIn ? t('uključena') : t('nije podešena')}</dd></div>
        <div><dt>{t('Istorija izmena')}</dt><dd><Pill tone={v.chain.ok ? 'ok' : 'bad'}>{v.chain.ok ? t('nepromenjena') : t('ne slaže se')}</Pill></dd></div>
      </dl>
      {v.findings.length === 0 && <div className="empty">{t('Nema nalaza.')}</div>}
      {v.findings.map((f) => (
        <section key={f.code}>
          <h3><Pill tone={LEVEL[f.level][1]}>{LEVEL[f.level][0]}</Pill> {f.text}</h3>
          {f.items.length > 0 && <p className="muted">{f.items.join(', ')}</p>}
          <p>{f.advice} {f.route && f.route !== '/bezbednost' && <Link to={f.route}>{t('Otvori')}</Link>}</p>
        </section>
      ))}
      <p className="muted">{t('Pregled gleda podešavanja i podatke ovog servisa. Ne zamenjuje bezbednosnu proveru servera, mreže i baze.')}</p>
    </div>
  )
}

function Settings() {
  const { can } = useAuth()
  const data = useQuery({ queryKey: ['security', 'settings'], queryFn: () => api<SettingsView>('GET', '/security/settings') })
  if (!data.data) return <PageState queries={[data]} />
  return (
    <>
      <SettingsForm key={data.data.settings.version} view={data.data} />
      {can('users.manage') && <ResetFactor />}
    </>
  )
}

/** Izgubljen telefon: administrator poništava drugu potvrdu korisnika, pa je on podešava ponovo. */
function ResetFactor() {
  const run = useRun()
  const [user, setUser] = useState<string | null>(null)
  const active = useQuery({ queryKey: ['users', 'second-factor'], queryFn: () => api<number[]>('GET', '/users/second-factor') })
  const users = useQuery({ queryKey: ['users'], queryFn: () => api<{ id: number; username: string }[]>('GET', '/users') })
  const options = (users.data ?? []).filter((u) => active.data?.includes(u.id)).map((u) => ({ value: String(u.id), label: u.username }))
  const reset = () =>
    run(async () => {
      if (!user || !(await confirmAction(t('Poništiti drugu potvrdu korisniku {name}? Prethodno proverite da li je to zaista on.', { name: options.find((o) => o.value === user)?.label ?? '' })))) throw new Cancelled()
      await api('DELETE', `/users/${user}/second-factor`)
      setUser(null)
    }, t('Druga potvrda je poništena.'))
  return (
    <div className="card pad">
      <h2>{t('Izgubljen telefon')}</h2>
      <Group align="end" gap="sm">
        <Select label={t('Korisnik')} data={options} value={user} onChange={setUser} />
        <ActionButton danger onClick={reset}>{t('Poništi drugu potvrdu')}</ActionButton>
      </Group>
    </div>
  )
}

function SettingsForm({ view }: { view: SettingsView }) {
  const run = useRun()
  const [s, setS] = useState<SecuritySettings>(view.settings)
  const set = (change: Partial<SecuritySettings>) => setS({ ...s, ...change })
  const roles = view.roles.map((r) => ({ value: String(r.id), label: r.name }))
  const number = (key: 'approvalHours' | 'inactiveDays' | 'keyMaxAgeDays', label: string) => <NumberInput label={label} min={1} value={s[key]} onChange={(v) => set({ [key]: Number(v) || 0 })} />
  return (
    <div className="card pad">
      <Stack gap="md">
        <h2>{t('Druga potvrda')}</h2>
        <MultiSelect label={t('Obavezna za uloge')} data={roles} value={s.secondFactorRoles.map(String)} onChange={(v) => set({ secondFactorRoles: v.map(Number) })} />
        <Checkbox label={t('Obavezna i za korisnike portala')} checked={s.secondFactorPortal} onChange={(e) => set({ secondFactorPortal: e.currentTarget.checked })} />
        <h2>{t('Odobrenje drugog lica')}</h2>
        {view.kinds.map((k) => (
          <Checkbox key={k.key} label={k.title} description={t('mogu da odobre: {count}', { count: k.holders })} checked={s.approvals.includes(k.key)} onChange={(e) => set({ approvals: e.currentTarget.checked ? [...s.approvals, k.key] : s.approvals.filter((x) => x !== k.key) })} />
        ))}
        {number('approvalHours', t('Koliko sati predlog važi'))}
        <h2>{t('Uloge iz grupa naloga firme')}</h2>
        <p className="muted">{t('Važi prva grupa sa spiska u kojoj je korisnik. Kada je spisak prazan, uloga ostaje ona koju je dao administrator.')}</p>
        {s.groups.map((g, i) => (
          <Group key={i} align="end" gap="sm">
            <TextInput label={t('Oznaka grupe')} value={g.group} onChange={(e) => set({ groups: s.groups.map((x, n) => (n === i ? { ...x, group: e.target.value } : x)) })} />
            <Select label={t('Uloga')} data={roles} value={g.roleId ? String(g.roleId) : null} onChange={(v) => set({ groups: s.groups.map((x, n) => (n === i ? { ...x, roleId: Number(v) } : x)) })} />
            <ActionButton small onClick={() => set({ groups: s.groups.filter((_, n) => n !== i) })}>{t('Ukloni')}</ActionButton>
          </Group>
        ))}
        <Group><ActionButton small onClick={() => set({ groups: [...s.groups, { group: '', roleId: 0, note: null }] })}>{t('Dodaj grupu')}</ActionButton></Group>
        <h2>{t('Prijava lozinkom i karticom')}</h2>
        <Checkbox label={t('Samo izabrani zaposleni, ostali nalogom firme')} checked={s.localRestricted} onChange={(e) => set({ localRestricted: e.currentTarget.checked })} />
        {s.localRestricted && <MultiSelect label={t('Nalozi za hitan slučaj')} data={view.employees.map((u) => ({ value: String(u.id), label: u.name }))} value={s.localUsers.map(String)} onChange={(v) => set({ localUsers: v.map(Number) })} />}
        <h2>{t('Granice za pregled')}</h2>
        {number('inactiveDays', t('Nalog je neaktivan posle dana'))}
        {number('keyMaxAgeDays', t('Ključ uređaja je star posle dana'))}
        <Group><ActionButton primary onClick={() => run(() => api('PUT', '/security/settings', s), t('Sačuvano.'))}>{t('Sačuvaj')}</ActionButton></Group>
      </Stack>
    </div>
  )
}

function Identities() {
  const run = useRun()
  const list = useQuery({ queryKey: ['company-identities'], queryFn: () => api<CompanyIdentity[]>('GET', '/company-identities') })
  const view = useQuery({ queryKey: ['security', 'settings'], queryFn: () => api<SettingsView>('GET', '/security/settings') })
  if (!list.data || !view.data) return <PageState queries={[list, view]} />
  const people = view.data.employees
  const link = (x: CompanyIdentity, userId: number | null) =>
    run(async () => {
      const who = people.find((p) => p.id === userId)?.name ?? ''
      if (!(await confirmAction(userId ? t('Povezati {account} sa korisnikom {name}? Od tada taj nalog firme ulazi kao taj korisnik.', { account: x.email ?? x.subject, name: who }) : t('Odvojiti nalog firme {account}?', { account: x.email ?? x.subject })))) throw new Cancelled()
      return api('PUT', `/company-identities/${x.id}`, { identityId: x.id, userId, version: x.version })
    }, t('Sačuvano.'))
  return (
    <div className="card">
      <p className="muted">{t('Ovde se pojavi svako ko pokuša da se prijavi nalogom firme. Ulazi tek kada ga povežete. Mejl je samo pomoć pri prepoznavanju; veza se pamti po stalnoj oznaci naloga.')}</p>
      <DataTable<CompanyIdentity>
        rows={list.data}
        rowKey={(x) => x.id}
        columns={[
          { title: t('Nalog firme'), render: (x) => <>{x.name ?? x.email ?? x.subject}<span className="sub">{x.email}</span><span className="sub">{x.subject}</span></> },
          { title: t('Grupe'), render: (x) => x.groups.map((g) => <span key={g} className="sub">{g}</span>) },
          { title: t('Poslednja prijava'), render: (x) => dt(x.lastSeenUtc) },
          { title: t('Korisnik'), render: (x) => <Select aria-label={t('Korisnik za {account}', { account: x.email ?? x.subject })} placeholder={t('nije povezan')} searchable data={people.map((p) => ({ value: String(p.id), label: p.name }))} value={x.userId ? String(x.userId) : null} onChange={(v) => v && Number(v) !== x.userId && void link(x, Number(v))} /> },
          { title: '', render: (x) => x.userId && <ActionButton small danger onClick={() => link(x, null)}>{t('Odvoji')}</ActionButton> },
        ]}
      />
    </div>
  )
}

const today = () => new Date().toISOString().slice(0, 10)
function Chain() {
  const run = useRun()
  const [period, setPeriod] = useState({ from: today().slice(0, 8) + '01', to: today() })
  const [result, setResult] = useState<ChainCheck | null>(null)
  const exportFile = () =>
    run(async () => {
      const file = await api<{ fileName: string; content: string; lines: number; lastHash: string }>('POST', `/security/chain/export?from=${period.from}&to=${period.to}`)
      const url = URL.createObjectURL(new Blob([file.content], { type: 'application/x-ndjson' }))
      Object.assign(document.createElement('a'), { href: url, download: file.fileName }).click()
      URL.revokeObjectURL(url)
      return file
    }, (f) => t('Izvezeno zapisa: {count}.', { count: f.lines }))
  return (
    <div className="card pad">
      <Stack gap="md">
        <p className="muted">{t('Svaki zapis nosi pečat koji zavisi od prethodnog, pa se naknadna izmena vidi. Ko ima pun pristup bazi može da izračuna sve pečate iznova; zato izvoz povremeno sačuvajte van ovog servera.')}</p>
        <Group align="end" gap="sm">
          <TextInput type="date" label={t('Od dana')} value={period.from} onChange={(e) => setPeriod({ ...period, from: e.currentTarget.value })} />
          <TextInput type="date" label={t('Do dana')} value={period.to} onChange={(e) => setPeriod({ ...period, to: e.currentTarget.value })} />
          <ActionButton primary onClick={exportFile}>{t('Izvezi sa pečatima')}</ActionButton>
          <ActionButton onClick={async () => setResult((await run(() => api<ChainCheck>('POST', '/security/chain/verify'))) ?? null)}>{t('Proveri celu istoriju')}</ActionButton>
          <FileButton accept=".ndjson" onChange={(file) => file && void file.text().then((content) => run(() => api<ChainCheck>('POST', '/security/chain/check-file', { content }))).then((r) => setResult(r ?? null))}>
            {(props) => <Button {...props} variant="default">{t('Proveri sačuvan fajl')}</Button>}
          </FileButton>
        </Group>
        {result && (
          <div role="status">
            <Pill tone={result.ok ? 'ok' : 'bad'}>{result.ok ? t('nepromenjeno') : t('ne slaže se')}</Pill> {result.text}
            {result.lastHash && <span className="sub">{t('Poslednji pečat: {hash}', { hash: result.lastHash })}</span>}
          </div>
        )}
      </Stack>
    </div>
  )
}
