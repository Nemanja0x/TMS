import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Modal } from '@mantine/core'
import { api } from '../../api/client'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { FieldForm, type Option } from '../../components/FieldForm'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { t } from '../../i18n'
import { dt, fmt } from '../../lib/format'
import { nm, useLookups } from '../../lib/lookups'
import { useRun } from '../../lib/useRun'
import { APPROVE, MANAGE, useChoices } from './common'
import { RecordList } from './shared'
import type { ConditionRow, GoodsProfile } from './types'

const ONOFF: Option[] = [['yes', t('uključeno')], ['no', t('isključeno')]]
const flag = (v: unknown) => (v === 'yes' ? true : v === 'no' ? false : null)
const range = (a: number | null, b: number | null, unit: string) => (a === null && b === null ? '–' : `${a === null ? '…' : fmt(a, 2)} – ${b === null ? '…' : fmt(b, 2)} ${unit}`)

export function ConditionsTab() {
  const { can } = useAuth()
  const L = useLookups()
  const run = useRun()
  const pick = useChoices()
  const [entering, setEntering] = useState<ConditionRow | null>(null)
  const list = useQuery({ queryKey: ['blending', 'conditions'], queryFn: () => api<ConditionRow[]>('GET', '/blending/conditions'), refetchInterval: 30000 })
  return (
    <>
      <div className="card">
        <h3>{t('Stanje robe u rezervoarima')}</h3>
        <p className="muted">{t('Poslednja poznata temperatura, pritisak i zauzeće prema granicama koje ste upisali. Pritisak i zauzeće su samo podaci; iz njih se količina ne preračunava.')}</p>
        {!list.data ? <PageState queries={[list]} /> : <DataTable rows={list.data} rowKey={(r) => r.tankId} columns={[
          { title: t('Rezervoar'), render: (r) => <>{r.tank}<span className="sub">{r.material}{r.profile?.unNumber && ` · UN ${r.profile.unNumber}`}</span></> },
          { title: t('Temperatura, °C'), num: true, render: (r) => <>{r.temperatureC === null ? '–' : fmt(r.temperatureC, 1)}{r.temperatureUtc && <span className="sub">{dt(r.temperatureUtc)}</span>}</> },
          { title: t('Pritisak, bar'), num: true, render: (r) => <>{r.pressureBar === null ? '–' : fmt(r.pressureBar, 2)}{r.pressureUtc && <span className="sub">{dt(r.pressureUtc)}</span>}</> },
          { title: t('Zauzeće'), num: true, render: (r) => <>{fmt(r.fillPercent, 1)} %<span className="sub">{r.fillEntered ? t('upisano') : t('po knjigama')}</span></> },
          { title: t('Azot i grejanje'), render: (r) => <>{r.nitrogenOn === null ? '–' : r.nitrogenOn ? t('uključeno') : t('isključeno')} / {r.heatingOn === null ? '–' : r.heatingOn ? t('uključeno') : t('isključeno')}</> },
          { title: t('Ocena'), render: (r) => r.warnings.length > 0 ? r.warnings.map((w) => <div key={w}><Pill tone="bad">{w}</Pill></div>) : r.profile ? <Pill tone="ok">{t('bez primedbi')}</Pill> : <span className="muted">{t('granice nisu upisane')}</span> },
          { title: '', render: (r) => can(MANAGE) && <ActionButton small onClick={() => setEntering(r)}>{t('Upiši stanje')}</ActionButton> },
        ]} />}
      </div>
      <RecordList<GoodsProfile>
        title={t('Osobine robe')} path="/blending/profiles" canEdit={can(APPROVE)} addLabel={t('Dodaj robu')} initial={{ heatingRequired: false, nitrogenRequired: false }}
        help={t('Vrednosti prepišite iz bezbednosnog lista i svojih uputstava; program ih ne predlaže.')}
        columns={[
          { title: t('Roba'), render: (p) => nm(L.materials, p.materialId) },
          { title: t('UN broj, klasa, grupa'), render: (p) => [p.unNumber && `UN ${p.unNumber}`, p.hazardClass, p.packingGroup].filter(Boolean).join(', ') || '–' },
          { title: t('Temperatura'), render: (p) => range(p.minTemperatureC, p.maxTemperatureC, '°C') },
          { title: t('Pritisak'), render: (p) => range(p.minPressureBar, p.maxPressureBar, 'bar') },
          { title: t('Traži'), render: (p) => [p.heatingRequired && t('grejanje'), p.nitrogenRequired && t('azot')].filter(Boolean).join(', ') || '–' },
          { title: t('Cena za 1000 L'), num: true, render: (p) => fmt(p.pricePer1000, 2) },
          { title: t('Spušta se u'), render: (p) => p.downgradeToMaterialId ? nm(L.materials, p.downgradeToMaterialId) : '–' },
        ]}
        fields={[
          { k: 'materialId', label: t('Roba *'), type: 'select', options: pick.materials }, { k: 'unNumber', label: t('UN broj') }, { k: 'hazardClass', label: t('Klasa opasnosti') }, { k: 'packingGroup', label: t('Pakovna grupa (I, II ili III)') },
          { k: 'minTemperatureC', label: t('Najniža temperatura, °C'), type: 'number', nullable: true }, { k: 'maxTemperatureC', label: t('Najviša temperatura, °C'), type: 'number', nullable: true },
          { k: 'minPressureBar', label: t('Najniži pritisak, bar'), type: 'number', nullable: true }, { k: 'maxPressureBar', label: t('Najviši pritisak, bar'), type: 'number', nullable: true },
          { k: 'maxFillPercent', label: t('Najveće zauzeće, %'), type: 'number', nullable: true, hint: t('Koristi se i kao granica pri mešanju.') }, { k: 'pricePer1000', label: t('Cena za 1000 L'), type: 'number', nullable: true, hint: t('Samo za poređenje mešavina.') },
          { k: 'downgradeToMaterialId', label: t('Spušta se u'), type: 'select', options: pick.materials }, { k: 'heatingRequired', label: t('Traži grejanje'), type: 'check' }, { k: 'nitrogenRequired', label: t('Traži azot'), type: 'check' }, { k: 'note', label: t('Napomena'), wide: true },
        ]}
      />
      {entering && (
        <Modal opened onClose={() => setEntering(null)} size={720} title={t('Stanje rezervoara {name}', { name: entering.tank })}>
          <FieldForm initial={{}} onSubmit={async (v) => { if (await run(() => api('POST', '/blending/conditions', { ...v, tankId: entering.tankId, nitrogenOn: flag(v.nitrogenOn), heatingOn: flag(v.heatingOn) }), t('Sačuvano.'))) setEntering(null) }} fields={[
            { k: 'temperatureC', label: t('Temperatura, °C'), type: 'number', nullable: true }, { k: 'pressureBar', label: t('Pritisak, bar'), type: 'number', nullable: true }, { k: 'fillPercent', label: t('Zauzeće, %'), type: 'number', nullable: true },
            { k: 'nitrogenOn', label: t('Azot'), type: 'select', raw: true, options: () => ONOFF }, { k: 'heatingOn', label: t('Grejanje'), type: 'select', raw: true, options: () => ONOFF }, { k: 'note', label: t('Napomena'), wide: true },
          ]} />
        </Modal>
      )}
    </>
  )
}
