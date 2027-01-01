import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Modal } from '@mantine/core'
import { useSearchParams } from 'react-router'
import { api } from '../../api/client'
import type { Company, DocumentType, NotificationKind, NotificationRule, OutboundMessage, PrinterDevice } from '../../api/types'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { FieldForm } from '../../components/FieldForm'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { TabBar } from '../../components/TabBar'
import { languages, t } from '../../i18n'
import { PageHeader } from '../../layout/PageHeader'
import { dt } from '../../lib/format'
import { byId, useLookups } from '../../lib/lookups'
import { CHANNEL, DOCUMENT, NOTICE, SENDING } from '../../lib/outbound'
import { Cancelled, confirmAction } from '../../lib/prompts'
import { useRun } from '../../lib/useRun'

type Tab = 'slanja' | 'pravila' | 'stampaci'

/** Ko šta dobija, na koji štampač šta ide i šta nije stiglo. */
export function NotificationsPage() {
  const L = useLookups()
  const run = useRun()
  const [params, setParams] = useSearchParams()
  const tab = (params.get('deo') as Tab | null) ?? 'slanja'
  const messages = useQuery({ queryKey: ['notifications', 'messages'], queryFn: () => api<OutboundMessage[]>('GET', '/notifications/messages'), refetchInterval: 5000 })
  const rules = useQuery({ queryKey: ['notifications', 'rules'], queryFn: () => api<NotificationRule[]>('GET', '/notifications/rules') })
  const printers = useQuery({ queryKey: ['printers'], queryFn: () => api<PrinterDevice[]>('GET', '/printers') })
  const [rule, setRule] = useState<(Partial<NotificationRule> & { secret?: string }) | null>(null)
  const [printer, setPrinter] = useState<Partial<PrinterDevice> | null>(null)
  const [shown, setShown] = useState<OutboundMessage | null>(null)
  const remove = (path: string, name: string) =>
    run(async () => {
      if (!(await confirmAction(t('Obrisati {name}?', { name })))) throw new Cancelled()
      return api('DELETE', path)
    }, t('Obrisano.'))
  const failed = messages.data?.filter((m) => m.status === 'Failed' || m.status === 'GivenUp').length ?? 0
  const newRule = () => setRule({ channel: 'Email', active: true, language: 'sr', kinds: [] })
  const newPrinter = () => setPrinter({ active: true, copies: 1, types: [] })
  const ready = messages.data && rules.data && printers.data
  return (
    <>
      <PageHeader
        title={t('Obaveštenja i štampa')}
        middle={
          <TabBar<Tab>
            tabs={[
              ['slanja', failed ? t('Slanja ({n} neuspelih)', { n: failed }) : t('Slanja')],
              ['pravila', t('Ko šta dobija')],
              ['stampaci', t('Štampači')],
            ]}
            value={tab}
            onChange={(value) => setParams({ deo: value })}
          />
        }
        actions={tab === 'pravila' ? <ActionButton primary onClick={newRule}>{t('Novo obaveštenje')}</ActionButton> : tab === 'stampaci' ? <ActionButton primary onClick={newPrinter}>{t('Novi štampač')}</ActionButton> : undefined}
      />
      {!ready ? (
        <PageState queries={[messages, rules, printers]} />
      ) : tab === 'slanja' ? (
        <div className="card">
          <DataTable<OutboundMessage>
            rows={messages.data}
            rowKey={(m) => m.id}
            columns={[
              { title: t('Vreme'), render: (m) => dt(m.createdUtc) },
              { title: t('Poruka'), render: (m) => <><button type="button" className="link" onClick={() => setShown(m)}>{m.subject}</button><span className="sub">{m.kind ? NOTICE[m.kind] : m.channel === 'Print' ? '' : t('probna poruka')}</span></> },
              { title: t('Kako'), render: (m) => <>{CHANNEL[m.channel]}<span className="sub">{m.target}</span></> },
              { title: t('Stanje'), render: (m) => <><Pill tone={SENDING[m.status][1]}>{SENDING[m.status][0]}</Pill>{m.error && <span className="sub">{m.error}</span>}</> },
              { title: t('Pokušaja'), num: true, render: (m) => m.attempts },
              { title: t('Poslato'), render: (m) => dt(m.sentUtc) },
              {
                title: '',
                render: (m) =>
                  (m.status === 'Failed' || m.status === 'GivenUp') && (
                    <div className="row">
                      <ActionButton small onClick={() => run(() => api('POST', `/notifications/messages/${m.id}/retry`), t('Šalje se ponovo.'))}>{t('Pošalji ponovo')}</ActionButton>
                      {m.status === 'Failed' && <ActionButton small danger onClick={() => run(() => api('POST', `/notifications/messages/${m.id}/give-up`), t('Poruka se više ne šalje.'))}>{t('Odustani')}</ActionButton>}
                    </div>
                  ),
              },
            ]}
          />
        </div>
      ) : tab === 'pravila' ? (
        <div className="card">
          <DataTable<NotificationRule>
            rows={rules.data}
            rowKey={(r) => r.id}
            columns={[
              { title: t('Naziv'), render: (r) => <>{r.name} {!r.active && <Pill>{t('isključeno')}</Pill>}</> },
              { title: t('Adresa'), render: (r) => <>{r.target}<span className="sub">{CHANNEL[r.channel]}{r.channel === 'Webhook' && ` · ${r.hasSecret ? t('potpisano') : t('bez potpisa')}`}</span></> },
              { title: t('Događaji'), render: (r) => r.kinds.map((k) => NOTICE[k]).join(', ') },
              { title: t('Čiji podaci'), render: (r) => (r.companyId ? byId(L.companies, r.companyId)?.name : t('svi')) },
              {
                title: '',
                render: (r) => (
                  <div className="row">
                    <ActionButton small onClick={() => run(() => api('POST', `/notifications/rules/${r.id}/test`), t('Probna poruka je na redu za slanje.'))}>{t('Proba')}</ActionButton>
                    <ActionButton small onClick={() => setRule(r)}>{t('Izmeni')}</ActionButton>
                    <ActionButton small danger onClick={() => remove(`/notifications/rules/${r.id}`, r.name)}>{t('Obriši')}</ActionButton>
                  </div>
                ),
              },
            ]}
          />
        </div>
      ) : (
        <div className="card">
          <p className="muted">{t('Dokumenta se štampaju sama čim nastanu. Ako štampač ne radi, ostaju na spisku slanja i štampaju se kada proradi.')}</p>
          <DataTable<PrinterDevice>
            rows={printers.data}
            rowKey={(p) => p.id}
            columns={[
              { title: t('Naziv'), render: (p) => <>{p.name} {!p.active && <Pill>{t('isključen')}</Pill>}</> },
              { title: t('Adresa'), render: (p) => p.address },
              { title: t('Dobija sam'), render: (p) => (p.types.length ? p.types.map((d) => DOCUMENT[d]).join(', ') : t('sva dokumenta')) },
              { title: t('Primeraka'), num: true, render: (p) => p.copies },
              {
                title: '',
                render: (p) => (
                  <div className="row">
                    <ActionButton small onClick={() => setPrinter(p)}>{t('Izmeni')}</ActionButton>
                    <ActionButton small danger onClick={() => remove(`/printers/${p.id}`, p.name)}>{t('Obriši')}</ActionButton>
                  </div>
                ),
              },
            ]}
          />
        </div>
      )}
      {shown && (
        <Modal opened onClose={() => setShown(null)} size={760} title={shown.subject}>
          <p className="muted">{shown.target}</p>
          {shown.body && <pre className="message">{shown.channel === 'Webhook' ? JSON.stringify(JSON.parse(shown.body), null, 2) : shown.body}</pre>}
          <div className="row">
            {shown.documentIds.map((id, i) => <a key={id} href={`/api/documents/${id}/pdf`} target="_blank" rel="noopener">{t('Dokument {n} (PDF)', { n: i + 1 })}</a>)}
          </div>
        </Modal>
      )}
      {rule && (
        <Modal opened onClose={() => setRule(null)} size={860} title={rule.id ? rule.name : t('Novo obaveštenje')}>
          <FieldForm
            initial={rule}
            fields={[
              { k: 'name', label: t('Naziv *') },
              { k: 'channel', label: t('Kako'), type: 'select', raw: true, required: true, options: () => (['Email', 'Webhook'] as const).map((c) => [c, CHANNEL[c]]) },
              { k: 'target', label: t('Adresa *'), hint: t('E-pošta: jedna ili više adresa odvojenih zarezom. Webhook: puna https adresa.'), wide: true },
              { k: 'kinds', label: t('Događaji *'), type: 'multi', list: true, options: (Object.keys(NOTICE) as NotificationKind[]).map((k): [string, string] => [k, NOTICE[k]]) },
              { k: 'companyId', label: t('Samo podaci kompanije'), hint: t('Kupac dobija samo svoje stavke i dokumenta. Prazno: sve, za zaposlene na terminalu.'), type: 'select', options: () => (L.companies as Company[]).map((c) => [c.id, c.name ?? '']) },
              { k: 'language', label: t('Jezik poruke'), type: 'select', raw: true, required: true, options: () => languages.map((l) => [l.value, l.label]) },
              { k: 'secret', label: t('Ključ za potpis (webhook)'), hint: rule.hasSecret ? t('Ključ postoji i ne može se pročitati. Upišite nov samo ako ga menjate.') : t('Bar 16 znakova; primalac njime proverava da je poruka stigla odavde.'), type: 'password' },
              { k: 'attachDocuments', label: t('Priloži dokumenta u PDF-u (e-pošta)'), type: 'check' },
              { k: 'active', label: t('Uključeno'), type: 'check' },
            ]}
            onSubmit={async (values) => { if (await run(() => api(rule.id ? 'PUT' : 'POST', '/notifications/rules' + (rule.id ? `/${rule.id}` : ''), values), t('Sačuvano.'))) setRule(null) }}
          />
        </Modal>
      )}
      {printer && (
        <Modal opened onClose={() => setPrinter(null)} size={760} title={printer.id ? printer.name : t('Novi štampač')}>
          <FieldForm
            initial={printer}
            fields={[
              { k: 'name', label: t('Naziv *') },
              { k: 'address', label: t('Adresa *'), hint: t('ipp://štampač/ipp/print, ili tcp://štampač:9100 ako štampač sam čita PDF.') },
              { k: 'types', label: t('Dokumenta koja dobija sam'), hint: t('Ništa izabrano: sva.'), type: 'multi', list: true, options: (Object.keys(DOCUMENT) as DocumentType[]).map((d): [string, string] => [d, DOCUMENT[d] ?? d]) },
              { k: 'copies', label: t('Primeraka'), type: 'number' },
              { k: 'active', label: t('Uključen'), type: 'check' },
            ]}
            onSubmit={async (values) => { if (await run(() => api(printer.id ? 'PUT' : 'POST', '/printers' + (printer.id ? `/${printer.id}` : ''), values), t('Sačuvano.'))) setPrinter(null) }}
          />
        </Modal>
      )}
    </>
  )
}
