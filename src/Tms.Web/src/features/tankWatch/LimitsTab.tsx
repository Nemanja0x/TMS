import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Modal } from '@mantine/core'
import { api } from '../../api/client'
import type { Tank } from '../../api/types'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { FieldForm, type Field } from '../../components/FieldForm'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { t } from '../../i18n'
import { fmt } from '../../lib/format'
import { nm, useLookups } from '../../lib/lookups'
import { useRun } from '../../lib/useRun'
import { KIND, MANAGE, PRIORITY } from './labels'
import type { AlarmKind, AlarmPriority, TankLimits, WatchSettings } from './types'

const number = (k: string, label: string, hint?: string): Field => ({ k, label, hint, type: 'number', nullable: true })
const LEVELS: AlarmKind[] = ['HighHigh', 'High', 'Low', 'LowLow', 'TempHigh', 'TempLow', 'RiseFast', 'FallFast', 'UnexpectedMove', 'MeasurementLost', 'MeasurementFrozen']
const priorities = () => (Object.keys(PRIORITY) as AlarmPriority[]).map((p): [string, string] => [p, PRIORITY[p][0]])

export function LimitsTab() {
  const { can } = useAuth()
  const L = useLookups()
  const limits = useQuery({ queryKey: ['tank-watch', 'limits'], queryFn: () => api<TankLimits[]>('GET', '/tank-watch/limits') })
  const [editing, setEditing] = useState<Tank | null>(null)
  const [settings, setSettings] = useState(false)
  if (!limits.data) return <PageState queries={[limits]} />
  const of = (tank: Tank) => limits.data.find((l) => l.tankId === tank.id)
  return (
    <div className="card">
      <div className="row"><h2>{t('Granice po rezervoaru')}</h2>{can(MANAGE) && <ActionButton small onClick={() => setSettings(true)}>{t('Opšta podešavanja')}</ActionButton>}</div>
      <p className="muted">{t('Granice unosite vi, prema dokumentaciji rezervoara. TMS ih ne predlaže i ne proverava prema propisima. Količine su u litrima.')}</p>
      <DataTable<Tank>
        rows={L.tanks}
        rowKey={(x) => x.id}
        rowClass={(x) => (of(x)?.active === false ? 'dim' : undefined)}
        columns={[
          { title: t('Rezervoar'), render: (x) => <>{x.name} {of(x)?.active === false && <Pill>{t('isključeno')}</Pill>}<span className="sub">{nm(L.materials, x.materialId)}</span></> },
          { title: t('Nizak nizak'), num: true, render: (x) => fmt(of(x)?.lowLowL) },
          { title: t('Nizak'), num: true, render: (x) => fmt(of(x)?.lowL) },
          { title: t('Visok'), num: true, render: (x) => fmt(of(x)?.highL) },
          { title: t('Visok visok'), num: true, render: (x) => fmt(of(x)?.highHighL) },
          { title: t('Kritično'), num: true, render: (x) => <>{fmt(of(x)?.criticalL)}{of(x)?.criticalLevelMm && <span className="sub">{fmt(of(x)?.criticalLevelMm)} mm</span>}</> },
          { title: t('Kapacitet'), num: true, render: (x) => fmt(x.capacityL) },
          { title: t('Temperatura, °C'), num: true, render: (x) => of(x)?.tempMinC != null || of(x)?.tempMaxC != null ? `${fmt(of(x)?.tempMinC, 1)} / ${fmt(of(x)?.tempMaxC, 1)}` : '–' },
          { title: '', render: (x) => can(MANAGE) && <ActionButton small onClick={() => setEditing(x)}>{t('Izmeni')}</ActionButton> },
        ]}
      />
      {editing && <LimitsModal tank={editing} limits={of(editing)} onClose={() => setEditing(null)} />}
      {settings && <SettingsModal onClose={() => setSettings(false)} />}
    </div>
  )
}

function LimitsModal({ tank, limits, onClose }: { tank: Tank; limits?: TankLimits; onClose: () => void }) {
  const run = useRun()
  return (
    <Modal opened onClose={onClose} size={860} title={t('Granice, rezervoar {name}', { name: tank.name })}>
      <p className="muted">{t('Kapacitet je {n} L. Prazno polje: ta granica se ne prati.', { n: fmt(tank.capacityL) })}</p>
      <FieldForm
        initial={limits ?? { hysteresisL: 0, delaySeconds: 30, active: true }}
        fields={[
          number('lowLowL', t('Nizak nizak, L')), number('lowL', t('Nizak, L')), number('highL', t('Visok, L')), number('highHighL', t('Visok visok, L')), number('criticalL', t('Kritična količina, L')), number('criticalLevelMm', t('Kritičan nivo, mm')),
          number('tempMinC', t('Najniža temperatura, °C')), number('tempMaxC', t('Najviša temperatura, °C')), number('maxRiseLph', t('Najbrže punjenje, L/h')), number('maxFallLph', t('Najbrže pražnjenje, L/h')),
          { k: 'hysteresisL', label: t('Povratna razlika, L'), hint: t('Koliko količina mora da se vrati preko granice da bi alarm prestao.'), type: 'number' },
          { k: 'delaySeconds', label: t('Kašnjenje, s'), hint: t('Koliko stanje mora da traje pre alarma. Kritična količina se javlja odmah.'), type: 'number' },
          number('idleThresholdL', t('Prag za neočekivano kretanje, L'), t('Prazno: važi opšti prag.')),
          { k: 'active', label: t('Prati ove granice'), type: 'check' },
          { k: 'note', label: t('Napomena'), wide: true },
        ]}
        onSubmit={async (values) => { if (await run(() => api('PUT', `/tank-watch/limits/${tank.id}`, values), t('Sačuvano.'))) onClose() }}
      />
    </Modal>
  )
}

function SettingsModal({ onClose }: { onClose: () => void }) {
  const run = useRun()
  const settings = useQuery({ queryKey: ['tank-watch', 'settings'], queryFn: () => api<WatchSettings>('GET', '/tank-watch/settings') })
  const data = settings.data
  const plain = (k: string, label: string, hint?: string): Field => ({ k, label, hint, type: 'number' })
  return (
    <Modal opened onClose={onClose} size={860} title={t('Opšta podešavanja nadzora')}>
      {!data ? <PageState queries={[settings]} /> : (
        <FieldForm
          initial={{ ...data, ...Object.fromEntries(LEVELS.map((k) => [`p${k}`, data.priorities.find((p) => p.kind === k)?.priority ?? ''])) }}
          fields={[
            plain('sampleSeconds', t('Čitanje merača, s')), plain('staleMinutes', t('Merenje zastareva posle, min')), plain('flowMinutes', t('Protok iz poslednjih, min')), plain('minFlowLph', t('Najmanji protok, L/h'), t('Ispod ovoga se rezervoar vodi kao miran.')),
            plain('idleThresholdL', t('Opšti prag za neočekivano kretanje, L')), plain('idleHours', t('U kom vremenu, h')), plain('settleMinutes', t('Smirivanje posle operacije, min')),
            plain('frozenMinutes', t('Zamrznuto tokom operacije, min'), t('0: ne proverava se.')), plain('frozenIdleHours', t('Zamrznuto u miru, h'), t('0: ne proverava se. Mnogi merači u miru zaista daju istu vrednost.')),
            plain('maxShelveHours', t('Najduže utišavanje, h')), plain('floodCount', t('Poplava: više od ovoliko alarma')), plain('floodMinutes', t('Poplava: za koliko minuta')), plain('remindMinutes', t('Ponovno obaveštenje posle, min'), t('0: ne šalje se.')), plain('testWarnDays', t('Najava roka probe, dana')),
            { k: 'notifyFrom', label: t('Obaveštenja za prioritet i više'), type: 'select', raw: true, required: true, options: priorities },
            ...LEVELS.map((k): Field => ({ k: `p${k}`, label: t('Prioritet: {kind}', { kind: KIND[k] }), hint: t('Prazno: podrazumevani.'), type: 'select', raw: true, options: priorities })),
            { k: 'blockCritical', label: t('Ne odobravaj nova točenja u rezervoar i iz rezervoara u kritičnom stanju'), type: 'check' },
          ]}
          onSubmit={async (values) => {
            const list = LEVELS.filter((k) => values[`p${k}`]).map((kind) => ({ kind, priority: values[`p${kind}`] }))
            const rest = Object.fromEntries(Object.entries(values).filter(([k]) => !LEVELS.some((l) => k === `p${l}`)))
            if (await run(() => api('PUT', '/tank-watch/settings', { ...rest, priorities: list }), t('Sačuvano.'))) onClose()
          }}
        >
          <p className="notice-line">{t('Zabrana točenja uskraćuje samo odobrenje iz TMS-a. Ona nije zaštitna funkcija: ventile i pumpe zaustavlja automatika.')}</p>
        </FieldForm>
      )}
    </Modal>
  )
}
