import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { TextInput } from '@mantine/core'
import { api } from '../../api/client'
import { useAuth } from '../../auth/context'
import { DataTable } from '../../components/DataTable'
import { FieldForm } from '../../components/FieldForm'
import { PageState } from '../../components/PageState'
import { t } from '../../i18n'
import { fmt, money } from '../../lib/format'
import { terminalDay, useTerminal } from '../../lib/terminal'
import { useRun } from '../../lib/useRun'
import { MANAGE } from './labels'
import type { AssetReport, MaintenanceReport, MaintenanceSettings } from './types'

const orDash = (n: number | null, digits = 1) => (n === null ? '–' : fmt(n, digits))

/** Raspoloživost, kvarovi i troškovi po opremi u izabranom periodu. */
export function ReportTab() {
  const { can } = useAuth()
  const zone = useTerminal().data?.timeZone
  const [from, setFrom] = useState(() => terminalDay(zone, -90))
  const [to, setTo] = useState(() => terminalDay(zone))
  const report = useQuery({ queryKey: ['maintenance', 'report', from, to], queryFn: () => api<MaintenanceReport>('GET', `/maintenance/report?from=${from}&to=${to}`), enabled: !!from && !!to })
  return (
    <>
      <div className="card">
        <div className="row pad"><TextInput type="date" label={t('Od')} value={from} onChange={(e) => setFrom(e.currentTarget.value)} /><TextInput type="date" label={t('Do')} value={to} onChange={(e) => setTo(e.currentTarget.value)} />
          {report.data && <b>{t('Kvarova: {faults}, kasnih pregleda: {late}, trošak: {cost}', { faults: report.data.faults, late: report.data.lateInspections, cost: money(report.data.cost) })}</b>}</div>
        {!report.data ? <PageState queries={[report]} /> : (
          <DataTable<AssetReport>
            rows={report.data.assets}
            rowKey={(r) => r.assetId}
            columns={[
              { title: t('Oprema'), render: (r) => r.name },
              { title: t('Raspoloživost %'), num: true, render: (r) => orDash(r.reliability.availabilityPercent, 2) },
              { title: t('Van rada, h'), num: true, render: (r) => fmt(r.reliability.downHours, 1) },
              { title: t('Kvarova'), num: true, render: (r) => r.reliability.faults },
              { title: t('Između kvarova, h'), num: true, render: (r) => orDash(r.reliability.hoursBetweenFaults) },
              { title: t('Popravka, h'), num: true, render: (r) => orDash(r.reliability.hoursToRepair) },
              { title: t('Kasni pregledi'), num: true, render: (r) => r.lateInspections },
              { title: t('Delovi'), num: true, render: (r) => money(r.partsCost) },
              { title: t('Sati'), num: true, render: (r) => fmt(r.hours, 1) },
              { title: t('Trošak'), num: true, render: (r) => money(r.cost) },
            ]}
          />
        )}
        <p className="muted">{t('Crta znači da u periodu nema kvarova iz kojih bi se vreme izračunalo. Trošak se broji kada se nalog zatvori.')}</p>
      </div>
      {can(MANAGE) && <Settings />}
    </>
  )
}

function Settings() {
  const run = useRun()
  const settings = useQuery({ queryKey: ['maintenance', 'settings'], queryFn: () => api<MaintenanceSettings>('GET', '/maintenance/settings') })
  if (!settings.data) return <PageState queries={[settings]} />
  return (
    <div className="card">
      <h2>{t('Cena sata i pragovi upozorenja')}</h2>
      <p className="muted">{t('Pragovi su podešavanje programa, a ne granice iz standarda.')}</p>
      <FieldForm
        initial={{ ...settings.data }}
        fields={[
          { k: 'hourlyRate', label: t('Cena sata rada'), type: 'number' },
          { k: 'flowDropPercent', label: t('Pad protoka, %'), type: 'number' },
          { k: 'flowLoads', label: t('Koliko poslednjih točenja se poredi'), type: 'number' },
          { k: 'interruptions', label: t('Prekinutih točenja za 30 dana'), type: 'number' },
          { k: 'balanceDays', label: t('Dana sa prevelikom razlikom u 14 dana'), type: 'number' },
          { k: 'repeatedFaults', label: t('Kvarova iste opreme za 90 dana'), type: 'number' },
        ]}
        onSubmit={async (v) => { await run(() => api('PUT', '/maintenance/settings', v), t('Sačuvano.')) }}
      />
    </div>
  )
}
