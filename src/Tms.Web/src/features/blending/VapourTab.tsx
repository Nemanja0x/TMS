import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { TextInput } from '@mantine/core'
import { api } from '../../api/client'
import { useAuth } from '../../auth/context'
import { DataTable } from '../../components/DataTable'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { t } from '../../i18n'
import { dt, fmt, type Tone } from '../../lib/format'
import { nm, useLookups } from '../../lib/lookups'
import { APPROVE, daysAgo, MANAGE, nowIso, today, useChoices } from './common'
import { RecordList } from './shared'
import type { VapourFactor, VapourReport, VapourRun } from './types'

const STATE: Record<VapourRun['state'], [string, Tone]> = { Running: [t('radi'), 'ok'], Stopped: [t('ne radi'), ''], Fault: [t('kvar'), 'bad'] }

export function VapourTab() {
  const { can } = useAuth()
  const L = useLookups()
  const pick = useChoices()
  const [from, setFrom] = useState(daysAgo(30))
  const [to, setTo] = useState(today())
  const [started] = useState(nowIso)
  const report = useQuery({ queryKey: ['blending', 'vapour', from, to], queryFn: () => api<VapourReport>('GET', `/blending/vapour/report?from=${from}&to=${to}`), enabled: !!from && !!to })
  const r = report.data
  return (
    <>
      <div className="card">
        <h3>{t('Procena isparenja (nije zvaničan obračun)')}</h3>
        <div className="row"><TextInput type="date" label={t('Od')} value={from} onChange={(e) => setFrom(e.currentTarget.value)} /><TextInput type="date" label={t('Do')} value={to} onChange={(e) => setTo(e.currentTarget.value)} /></div>
        {!r ? <PageState queries={[report]} /> : (
          <>
            {r.missing.length > 0 && <p className="notice-line">{t('Bez koeficijenata, pa nisu u proceni: {list}', { list: r.missing.join(', ') })}</p>}
            <DataTable rows={r.rows} rowKey={(x) => x.materialId} columns={[
              { title: t('Roba'), render: (x) => <>{x.material}<span className="sub">{t('izvor: {text}', { text: x.source })}</span></> }, { title: t('Utovareno, L'), num: true, render: (x) => fmt(x.loadedL) }, { title: t('Primljeno, L'), num: true, render: (x) => fmt(x.receivedL) },
              { title: t('Pri pretakanju, kg'), num: true, render: (x) => fmt(x.emittedKg, 1) }, { title: t('Vraćeno, kg'), num: true, render: (x) => fmt(x.recoveredKg, 1) }, { title: t('Stajanje, kg'), num: true, render: (x) => fmt(x.standingKg, 1) }, { title: t('Ostaje, kg'), num: true, render: (x) => fmt(x.remainingKg, 1) },
            ]} />
            {r.units.length > 0 && <DataTable rows={r.units} rowKey={(u) => u.unit} columns={[{ title: t('Jedinica'), render: (u) => u.unit }, { title: t('Radila, h'), num: true, render: (u) => fmt(u.runningHours, 1) }, { title: t('U kvaru, h'), num: true, render: (u) => fmt(u.faultHours, 1) }, { title: t('Bez zapisa, h'), num: true, render: (u) => fmt(u.unknownHours, 1) }, { title: t('Vraćeno, L'), num: true, render: (u) => fmt(u.recoveredL) }]} />}
            {r.notes.map((n) => <p key={n} className="muted">{n}</p>)}
          </>
        )}
      </div>
      <RecordList<VapourRun> title={t('Rad jedinice za vraćanje para')} path="/blending/vapour/runs" canEdit={can(MANAGE)} addLabel={t('Dodaj zapis')} initial={{ state: 'Running', fromUtc: started }} help={t('Nov zapis bez kraja zatvara prethodni. Vraćena tečnost se ovde samo beleži i ne knjiži se na zalihe.')}
        columns={[{ title: t('Jedinica'), render: (x) => x.unit }, { title: t('Stanje'), render: (x) => <Pill tone={STATE[x.state][1]}>{STATE[x.state][0]}</Pill> }, { title: t('Od'), render: (x) => dt(x.fromUtc) }, { title: t('Do'), render: (x) => x.toUtc ? dt(x.toUtc) : t('još traje') }, { title: t('Vraćeno, L'), num: true, render: (x) => fmt(x.recoveredL) }, { title: t('Napomena'), render: (x) => x.note }]}
        fields={[{ k: 'unit', label: t('Jedinica *') }, { k: 'state', label: t('Stanje'), type: 'select', raw: true, required: true, options: () => Object.entries(STATE).map(([k, [label]]) => [k, label]) }, { k: 'fromUtc', label: t('Od'), type: 'date' }, { k: 'toUtc', label: t('Do'), type: 'date' }, { k: 'recoveredL', label: t('Vraćeno, L'), type: 'number', nullable: true }, { k: 'note', label: t('Napomena'), wide: true }]} />
      <RecordList<VapourFactor> title={t('Koeficijenti')} path="/blending/vapour/factors" canEdit={can(APPROVE)} addLabel={t('Dodaj koeficijente')} initial={{}} help={t('Koeficijente upisuje terminal, sa izvorom. Program ih ne predlaže.')}
        columns={[{ title: t('Roba'), render: (x) => nm(L.materials, x.materialId) }, { title: t('Utovar, g/m³'), num: true, render: (x) => fmt(x.loadingGPerM3, 2) }, { title: t('Prijem, g/m³'), num: true, render: (x) => fmt(x.receiptGPerM3, 2) }, { title: t('Stajanje, g na dan'), num: true, render: (x) => fmt(x.standingGPerDay, 2) }, { title: t('Vraća se, %'), num: true, render: (x) => fmt(x.recoveryPercent, 1) }, { title: t('Izvor'), render: (x) => x.source }]}
        fields={[{ k: 'materialId', label: t('Roba *'), type: 'select', options: pick.materials }, { k: 'loadingGPerM3', label: t('Utovar, g/m³'), type: 'number' }, { k: 'receiptGPerM3', label: t('Prijem, g/m³'), type: 'number' }, { k: 'standingGPerDay', label: t('Stajanje, g na dan'), type: 'number' }, { k: 'recoveryPercent', label: t('Vraća se, %'), type: 'number' }, { k: 'source', label: t('Izvor *'), wide: true }]} />
    </>
  )
}
