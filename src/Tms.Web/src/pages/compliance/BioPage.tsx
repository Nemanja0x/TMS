import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Modal, TextInput } from '@mantine/core'
import { useSearchParams } from 'react-router'
import { api } from '../../api/client'
import type { BioBalance, BioClaim, BioLot, BioLotView } from '../../api/types'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { Attachments } from '../../components/Attachments'
import { DataTable } from '../../components/DataTable'
import { FieldForm } from '../../components/FieldForm'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { TabBar } from '../../components/TabBar'
import { t } from '../../i18n'
import { PageHeader } from '../../layout/PageHeader'
import { BIO, BIO_CHOICES, day } from '../../lib/compliance'
import { fmt } from '../../lib/format'
import { nm, ofType, useLookups } from '../../lib/lookups'
import { ask, Cancelled } from '../../lib/prompts'
import { terminalDay, useTerminal } from '../../lib/terminal'
import { useRun } from '../../lib/useRun'

type Tab = 'primljene' | 'izdate' | 'bilans'

/** Poreklo biogoriva po bilansu mase: primljene potvrde, potvrde kupcima i bilans za period. */
export function BioPage() {
  const L = useLookups()
  const run = useRun()
  const { can } = useAuth()
  const [params, setParams] = useSearchParams()
  const tab = (params.get('deo') as Tab | null) ?? 'primljene'
  const terminal = useTerminal()
  const today = terminal.data ? terminalDay(terminal.data.timeZone) : null
  const lots = useQuery({ queryKey: ['bio', 'lots'], queryFn: () => api<BioLotView[]>('GET', '/bio/lots') })
  const claims = useQuery({ queryKey: ['bio', 'claims'], queryFn: () => api<BioClaim[]>('GET', '/bio/claims') })
  const [period, setPeriod] = useState<{ from: string; to: string } | null>(null)
  const range = period ?? (today ? { from: today.slice(0, 8) + '01', to: today } : null)
  const balance = useQuery({ queryKey: ['bio', 'balance', range], queryFn: () => api<BioBalance[]>('GET', `/bio/balance?from=${range?.from}&to=${range?.to}`), enabled: tab === 'bilans' && !!range?.from && !!range.to })
  const [lot, setLot] = useState<Partial<BioLot> | null>(null)
  const [claim, setClaim] = useState<object | null>(null)
  const may = can('compliance.manage')
  const companies = () => L.companies.map((c): [number, string] => [c.id, c.name ?? ''])
  const cancel = (c: BioClaim) =>
    run(async () => {
      const reason = await ask(t('Razlog poništavanja'))
      if (reason === null) throw new Cancelled()
      return api('POST', `/bio/claims/${c.id}/cancel`, { reason })
    }, t('Potvrda je poništena.'))
  return (
    <>
      <PageHeader
        title={t('Poreklo biogoriva')}
        middle={<TabBar<Tab> tabs={[['primljene', t('Primljene potvrde')], ['izdate', t('Izdate potvrde')], ['bilans', t('Bilans mase')]]} value={tab} onChange={(value) => setParams({ deo: value })} />}
        actions={
          !may || !today ? undefined : tab === 'primljene' ? (
            <ActionButton primary onClick={() => setLot({ kind: 'Fame', mjPerL: 33, receivedOn: today })}>{t('Upiši potvrdu')}</ActionButton>
          ) : tab === 'izdate' ? (
            <ActionButton primary onClick={() => setClaim({ day: today, kind: 'Fame' })}>{t('Izdaj potvrdu')}</ActionButton>
          ) : undefined
        }
      />
      {!lots.data || !claims.data ? (
        <PageState queries={[lots, claims]} />
      ) : tab === 'primljene' ? (
        <div className="card">
          <DataTable<BioLotView>
            rows={lots.data}
            rowKey={(x) => x.lot.id}
            rowClass={(x) => (x.lot.revoked ? 'dim' : undefined)}
            columns={[
              { title: t('Broj potvrde'), render: ({ lot: x }) => <>{x.number} {x.revoked && <Pill tone="bad">{t('opozvana')}</Pill>}<span className="sub">{day(x.receivedOn)}</span></> },
              { title: t('Biogorivo'), render: ({ lot: x }) => <>{BIO[x.kind]}<span className="sub">{[x.feedstock, x.country, x.scheme].filter(Boolean).join(' · ')}</span></> },
              { title: t('Vlasnik'), render: ({ lot: x }) => nm(L.companies, x.ownerId) },
              { title: t('Količina L15'), num: true, render: ({ lot: x }) => fmt(x.quantityL15) },
              { title: t('Ostalo'), num: true, render: (x) => fmt(x.remainingL15) },
              { title: t('g CO2eq/MJ'), num: true, render: ({ lot: x }) => <>{fmt(x.ghgGPerMj, 2)}{x.doubleCounting && <span className="sub">{t('dvostruko')}</span>}</> },
              { title: '', render: ({ lot: x }) => may && <div className="row"><ActionButton small onClick={() => setLot(x)}>{t('Izmeni')}</ActionButton><ActionButton small danger onClick={() => run(() => api('DELETE', `/bio/lots/${x.id}`), t('Obrisano.'))}>{t('Obriši')}</ActionButton></div> },
            ]}
          />
        </div>
      ) : tab === 'izdate' ? (
        <div className="card">
          <DataTable<BioClaim>
            rows={claims.data}
            rowKey={(c) => c.id}
            rowClass={(c) => (c.cancelled ? 'dim' : undefined)}
            columns={[
              { title: t('Broj'), render: (c) => <>{c.number} {c.cancelled && <Pill tone="bad">{t('poništena')}</Pill>}<span className="sub">{day(c.day)}</span></> },
              { title: t('Kupac'), render: (c) => <>{nm(L.companies, c.partnerId)}<span className="sub">{t('roba: {owner}', { owner: nm(L.companies, c.ownerId) })}</span></> },
              { title: t('Biogorivo'), render: (c) => BIO[c.kind] },
              { title: t('Količina L15'), num: true, render: (c) => fmt(c.quantityL15) },
              { title: t('g CO2eq/MJ'), num: true, render: (c) => fmt(c.ghgGPerMj, 2) },
              { title: '', render: (c) => <div className="row">{c.documentId && <a href={`/api/documents/${c.documentId}/pdf`} target="_blank" rel="noopener">{t('PDF')}</a>}{may && !c.cancelled && <ActionButton small danger onClick={() => cancel(c)}>{t('Poništi')}</ActionButton>}</div> },
            ]}
          />
        </div>
      ) : (
        <div className="card">
          <div className="row pad">
            <TextInput type="date" label={t('Od')} value={range?.from ?? ''} onChange={(e) => setPeriod({ from: e.currentTarget.value, to: range?.to ?? '' })} />
            <TextInput type="date" label={t('Do')} value={range?.to ?? ''} onChange={(e) => setPeriod({ from: range?.from ?? '', to: e.currentTarget.value })} />
          </div>
          {!balance.data ? (
            <PageState queries={[balance]} />
          ) : (
            <DataTable<BioBalance>
              rows={balance.data}
              rowKey={(b) => `${b.ownerId}-${b.kind}`}
              columns={[
                { title: t('Vlasnik'), render: (b) => <>{b.owner}<span className="sub">{BIO[b.kind]}</span></> },
                { title: t('Početno'), num: true, render: (b) => fmt(b.opening) },
                { title: t('Primljeno'), num: true, render: (b) => fmt(b.received) },
                { title: t('Izdato kupcima'), num: true, render: (b) => fmt(b.claimed) },
                { title: t('Preostale potvrde'), num: true, render: (b) => fmt(b.closing) },
                { title: t('Biogoriva u rezervoarima'), num: true, render: (b) => fmt(b.physical) },
                { title: t('Bez pokrića u robi'), num: true, render: (b) => (b.excess > 0 ? <Pill tone="bad">{fmt(b.excess)}</Pill> : '–') },
              ]}
            />
          )}
          <p className="muted">{t('Na kraju obračunskog perioda potvrda sme da ostane najviše koliko biogoriva ima u robi. Koliko traje period određuje vaša šema.')}</p>
        </div>
      )}
      {lot && (
        <Modal opened onClose={() => setLot(null)} size={860} title={lot.id ? lot.number : t('Primljena potvrda o održivosti')}>
          <FieldForm
            initial={lot}
            fields={[
              { k: 'number', label: t('Broj potvrde *') },
              { k: 'receivedOn', label: t('Datum *'), type: 'day' },
              { k: 'kind', label: t('Biogorivo *'), type: 'select', raw: true, required: true, options: () => BIO_CHOICES },
              { k: 'quantityL15', label: t('Količina L15 *'), type: 'number' },
              { k: 'ownerId', label: t('Vlasnik *'), type: 'select', required: true, options: companies },
              { k: 'supplierId', label: t('Dobavljač'), type: 'select', options: companies },
              { k: 'feedstock', label: t('Sirovina *') },
              { k: 'country', label: t('Zemlja porekla') },
              { k: 'scheme', label: t('Šema') },
              { k: 'mjPerL', label: t('Energija MJ/L *'), hint: t('Sa potvrde; uobičajeno 33 za FAME, 34 za HVO, 21 za etanol.'), type: 'number' },
              { k: 'ghgGPerMj', label: t('Emisija g CO2eq/MJ'), type: 'number' },
              { k: 'doubleCounting', label: t('Računa se dvostruko'), type: 'check' },
              { k: 'revoked', label: t('Opozvana'), type: 'check' },
              { k: 'note', label: t('Napomena'), wide: true },
            ]}
            onSubmit={async (values) => { if (await run(() => api(lot.id ? 'PUT' : 'POST', '/bio/lots' + (lot.id ? `/${lot.id}` : ''), values), t('Sačuvano.'))) setLot(null) }}
          />
          {lot.id && <Attachments entityType="BioLot" entityId={lot.id} />}
        </Modal>
      )}
      {claim && (
        <Modal opened onClose={() => setClaim(null)} size={760} title={t('Potvrda kupcu')}>
          <p className="muted">{t('Može se izdati najviše onoliko koliko je kupcu isporučeno. Najpre se troše najstarije primljene potvrde.')}</p>
          <FieldForm
            initial={{ ...claim }}
            fields={[
              { k: 'partnerId', label: t('Kupac *'), type: 'select', required: true, options: () => ofType(L, 'Customer').map((c) => [c.id, c.name ?? '']) },
              { k: 'ownerId', label: t('Vlasnik robe *'), type: 'select', required: true, options: companies },
              { k: 'kind', label: t('Biogorivo *'), type: 'select', raw: true, required: true, options: () => BIO_CHOICES },
              { k: 'quantityL15', label: t('Količina L15 *'), type: 'number' },
              { k: 'day', label: t('Datum *'), type: 'day' },
              { k: 'lotId', label: t('Samo iz potvrde'), type: 'select', options: () => (lots.data ?? []).filter((x) => x.remainingL15 > 0).map((x) => [x.lot.id, x.lot.number]) },
              { k: 'note', label: t('Napomena'), wide: true },
            ]}
            submitLabel={t('Izdaj potvrdu')}
            onSubmit={async (values) => { if (await run(() => api('POST', '/bio/claims', values), t('Potvrda je izdata.'))) setClaim(null) }}
          />
        </Modal>
      )}
    </>
  )
}
