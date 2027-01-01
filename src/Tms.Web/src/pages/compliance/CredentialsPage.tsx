import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Checkbox, Modal } from '@mantine/core'
import { useSearchParams } from 'react-router'
import { api } from '../../api/client'
import type { Credential, CredentialType, CredentialView } from '../../api/types'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { Attachments } from '../../components/Attachments'
import { DataTable } from '../../components/DataTable'
import { FieldForm, type Option } from '../../components/FieldForm'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { TabBar } from '../../components/TabBar'
import { t } from '../../i18n'
import { PageHeader } from '../../layout/PageHeader'
import { CREDENTIAL, day, SUBJECT } from '../../lib/compliance'
import { hasType, nm, useLookups } from '../../lib/lookups'
import { Cancelled, confirmAction } from '../../lib/prompts'
import { useRun } from '../../lib/useRun'

type Tab = 'stanje' | 'vrste'
const UNITS: [string, string][] = [['Truck', t('Kamion')], ['Trailer', t('Prikolica')], ['SemiTrailer', t('Poluprikolica')], ['Wagon', t('Vagon cisterna')]]
const GROUPS: [string, string][] = [['Diesel', t('dizel')], ['Gasoline', t('benzin')], ['JetFuel', t('mlazno gorivo')], ['HeatingOil', t('lož ulje')], ['Biocomponent', t('biokomponenta')]]

/** Dozvole, obuke i pregledi: ko šta ima, šta ističe i šta nedostaje. */
export function CredentialsPage() {
  const L = useLookups()
  const run = useRun()
  const { can } = useAuth()
  const [params, setParams] = useSearchParams()
  const tab = (params.get('deo') as Tab | null) ?? 'stanje'
  const [all, setAll] = useState(false)
  const overview = useQuery({ queryKey: ['credentials', 'overview'], queryFn: () => api<CredentialView[]>('GET', '/credentials/overview') })
  const records = useQuery({ queryKey: ['credentials'], queryFn: () => api<Credential[]>('GET', '/credentials') })
  const types = useQuery({ queryKey: ['credential-types'], queryFn: () => api<CredentialType[]>('GET', '/credential-types') })
  const [record, setRecord] = useState<Partial<Credential> | null>(null)
  const [type, setType] = useState<Partial<CredentialType> | null>(null)
  const manage = can('compliance.manage')
  const may = manage || can('master.edit')
  const subjects = (typeId: number | undefined): Option[] => {
    const kind = types.data?.find((x) => x.id === typeId)?.subject
    return kind === 'Driver' ? L.persons.map((p) => [p.id, `${p.firstName} ${p.lastName}`]) : kind === 'Carrier' ? L.companies.filter((c) => hasType(c, 'Carrier')).map((c) => [c.id, c.name ?? '']) : L.transportUnits.map((u) => [u.id, u.registrationNumber ?? ''])
  }
  const rows = overview.data?.filter((v) => all || v.state !== 'Valid') ?? []
  return (
    <>
      <PageHeader
        title={t('Dozvole i obuke')}
        middle={<TabBar<Tab> tabs={[['stanje', t('Stanje')], ['vrste', t('Šta terminal traži')]]} value={tab} onChange={(value) => setParams({ deo: value })} />}
        actions={tab === 'vrste' && manage ? <ActionButton primary onClick={() => setType({ subject: 'Driver', blocking: true, warnDays: 30, validMonths: 12, active: true, unitKinds: [], groups: [] })}>{t('Nova vrsta')}</ActionButton> : undefined}
      />
      {!overview.data || !records.data || !types.data ? (
        <PageState queries={[overview, records, types]} />
      ) : tab === 'stanje' ? (
        <div className="card">
          <Checkbox label={t('Prikaži i važeće')} checked={all} onChange={(e) => setAll(e.currentTarget.checked)} mb="sm" />
          {rows.length === 0 ? (
            <div className="empty">{types.data.length ? t('Sve što terminal traži je važeće.') : t('Nije upisano šta terminal traži od vozača, vozila i prevoznika.')}</div>
          ) : (
            <DataTable<CredentialView>
              rows={rows}
              rowKey={(v) => `${v.typeId}-${v.subjectId}`}
              columns={[
                { title: t('Na koga se odnosi'), render: (v) => <>{v.name}<span className="sub">{SUBJECT[v.subject]}{v.subject !== 'Carrier' && ` · ${nm(L.companies, v.carrierId)}`}</span></> },
                { title: t('Šta se traži'), render: (v) => <>{v.type}{!v.blocking && <span className="sub">{t('ne sprečava ulazak')}</span>}</> },
                { title: t('Stanje'), render: (v) => <Pill tone={CREDENTIAL[v.state][1]}>{CREDENTIAL[v.state][0]}</Pill> },
                { title: t('Važi do'), render: (v) => <>{day(v.validUntil)}{v.daysLeft != null && v.daysLeft >= 0 && v.state === 'DueSoon' && <span className="sub">{t('još {n} dana', { n: v.daysLeft })}</span>}</> },
                { title: t('Broj'), render: (v) => v.number ?? '–' },
                {
                  title: '',
                  render: (v) =>
                    may && (
                      <div className="row">
                        <ActionButton small primary={v.state !== 'Valid'} onClick={() => setRecord({ typeId: v.typeId, subjectId: v.subjectId })}>{v.credentialId ? t('Upiši novu') : t('Upiši')}</ActionButton>
                        {v.credentialId && <ActionButton small onClick={() => setRecord(records.data.find((c) => c.id === v.credentialId) ?? null)}>{t('Izmeni')}</ActionButton>}
                      </div>
                    ),
                },
              ]}
            />
          )}
        </div>
      ) : (
        <div className="card">
          <p className="muted">{t('Upišite šta vaš terminal i propisi vaše zemlje traže. Bez obavezne dozvole vozilo ne može u red čekanja.')}</p>
          <DataTable<CredentialType>
            rows={types.data}
            rowKey={(x) => x.id}
            columns={[
              { title: t('Naziv'), render: (x) => <>{x.name} {!x.active && <Pill>{t('isključena')}</Pill>}</> },
              { title: t('Od koga'), render: (x) => <>{SUBJECT[x.subject]}{x.unitKinds.length > 0 && <span className="sub">{x.unitKinds.map((k) => UNITS.find((u) => u[0] === k)?.[1] ?? k).join(', ')}</span>}</> },
              { title: t('Za koju robu'), render: (x) => (x.groups.length ? x.groups.map((g) => GROUPS.find((u) => u[0] === g)?.[1] ?? g).join(', ') : t('sva')) },
              { title: t('Obavezna'), render: (x) => (x.blocking ? t('da') : t('samo upozorenje')) },
              { title: t('Upozorenje pre, dana'), num: true, render: (x) => x.warnDays },
              {
                title: '',
                render: (x) =>
                  manage && (
                    <div className="row">
                      <ActionButton small onClick={() => setType(x)}>{t('Izmeni')}</ActionButton>
                      <ActionButton small danger onClick={() => run(async () => { if (!(await confirmAction(t('Obrisati {name}?', { name: x.name })))) throw new Cancelled(); return api('DELETE', `/credential-types/${x.id}`) }, t('Obrisano.'))}>{t('Obriši')}</ActionButton>
                    </div>
                  ),
              },
            ]}
          />
        </div>
      )}
      {record && types.data && (
        <Modal opened onClose={() => setRecord(null)} size={760} title={types.data.find((x) => x.id === record.typeId)?.name ?? t('Dozvola')}>
          <FieldForm
            initial={record}
            fields={[
              { k: 'subjectId', label: t('Na koga se odnosi'), type: 'select', required: true, options: () => subjects(record.typeId) },
              { k: 'number', label: t('Broj') },
              { k: 'issuedBy', label: t('Ko je izdao') },
              { k: 'issuedOn', label: t('Izdato'), type: 'day' },
              { k: 'validUntil', label: t('Važi do'), hint: t('Prazno: računa se od datuma izdavanja.'), type: 'day' },
              { k: 'note', label: t('Napomena'), wide: true },
              { k: 'revoked', label: t('Opozvana'), type: 'check' },
            ]}
            onSubmit={async (values) => { if (await run(() => api(record.id ? 'PUT' : 'POST', '/credentials' + (record.id ? `/${record.id}` : ''), values), t('Sačuvano.'))) setRecord(null) }}
          />
          {record.id && <Attachments entityType="Credential" entityId={record.id} />}
        </Modal>
      )}
      {type && (
        <Modal opened onClose={() => setType(null)} size={760} title={type.id ? type.name : t('Nova vrsta')}>
          <FieldForm
            initial={type}
            fields={[
              { k: 'name', label: t('Naziv *') },
              { k: 'subject', label: t('Od koga'), type: 'select', raw: true, required: true, options: () => Object.entries(SUBJECT) },
              { k: 'unitKinds', label: t('Za koja vozila'), hint: t('Ništa izabrano: sva drumska vozila.'), type: 'multi', list: true, options: UNITS },
              { k: 'groups', label: t('Za koju robu'), hint: t('Ništa izabrano: sva.'), type: 'multi', list: true, options: GROUPS },
              { k: 'validMonths', label: t('Uobičajeno trajanje, meseci'), hint: t('0: rok se upisuje svaki put.'), type: 'number' },
              { k: 'warnDays', label: t('Upozorenje pre, dana'), type: 'number' },
              { k: 'blocking', label: t('Bez nje vozilo ne može u red čekanja'), type: 'check' },
              { k: 'active', label: t('Uključena'), type: 'check' },
            ]}
            onSubmit={async (values) => { if (await run(() => api(type.id ? 'PUT' : 'POST', '/credential-types' + (type.id ? `/${type.id}` : ''), values), t('Sačuvano.'))) setType(null) }}
          />
        </Modal>
      )}
    </>
  )
}
