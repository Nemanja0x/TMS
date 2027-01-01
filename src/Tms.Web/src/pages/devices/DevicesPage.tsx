import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Modal, NativeSelect } from '@mantine/core'
import { api } from '../../api/client'
import type { DeviceProtocol, Equipment, EquipmentView } from '../../api/types'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { FieldForm } from '../../components/FieldForm'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { t } from '../../i18n'
import { PageHeader } from '../../layout/PageHeader'
import { deviceState, places, PORT, PROTOCOL, PROTOCOLS, TARGET } from '../../lib/devices'
import { dt } from '../../lib/format'
import { useLookups } from '../../lib/lookups'
import { Cancelled, confirmAction } from '../../lib/prompts'
import { useRun } from '../../lib/useRun'
import { DeviceModal } from './DeviceModal'

const MANAGE = 'equipment.manage'

/** Uređaji koje servis čita neposredno: da li se javljaju, da li su potvrđeni i pomoć pri povezivanju. */
export function DevicesPage() {
  const { can } = useAuth()
  const L = useLookups()
  const list = useQuery({ queryKey: ['equipment'], queryFn: () => api<EquipmentView[]>('GET', '/equipment'), refetchInterval: 10000 })
  const [editing, setEditing] = useState<Partial<Equipment> | null>(null)
  const [openId, setOpen] = useState<number | null>(null)
  const opened = list.data?.find((d) => d.equipment.id === openId)
  return (
    <>
      <PageHeader title={t('Uređaji')} actions={can(MANAGE) && <ActionButton primary onClick={() => setEditing({ target: 'Tank', active: true, unitId: 1, units: 'Metric', pollMs: 2000, timeoutMs: 2000, points: [] })}>{t('Novi uređaj')}</ActionButton>} />
      <p className="muted">{t('Merači nivoa, vage, računari protoka i rampe koje servis čita neposredno, bez sistema automatike. Uređaj se koristi tek kada se očitavanje uporedi sa pokazivačem i potvrdi.')}</p>
      {!list.data ? <PageState queries={[list]} /> : list.data.length === 0 ? <div className="card empty">{t('Nijedan uređaj nije povezan neposredno.')}</div> : (
        <div className="card">
          <DataTable<EquipmentView>
            rows={list.data}
            rowKey={(d) => d.equipment.id}
            rowClass={(d) => (d.equipment.active ? undefined : 'dim')}
            columns={[
              { title: t('Uređaj'), render: ({ equipment: e }) => <>{can(MANAGE) ? <button type="button" className="link" onClick={() => setOpen(e.id)}>{e.name}</button> : e.name}<span className="sub">{PROTOCOL[e.protocol]}</span></> },
              { title: t('Meri ili pokreće'), render: ({ equipment: e, targetName }) => <>{TARGET[e.target]}<span className="sub">{e.target === 'Gate' ? places(L, 'Gate').find(([id]) => id === e.targetId)?.[1] : targetName}</span></> },
              { title: t('Adresa'), render: ({ equipment: e }) => <>{e.host}:{e.port}<span className="sub">{t('jedinica {n}', { n: e.unitId })}</span></> },
              { title: t('Veza'), render: (d) => <><Pill tone={deviceState(d)[1]}>{deviceState(d)[0]}</Pill>{d.state?.error && <span className="sub">{d.state.error}</span>}{d.state?.sinceUtc && <span className="sub">{t('od {time}', { time: dt(d.state.sinceUtc) })}</span>}</> },
              { title: t('Potvrda'), render: (d) => d.missing.length > 0 ? <><Pill tone="warn">{t('nedostaju signali')}</Pill><span className="sub">{d.missing.slice(0, 6).join(', ')}{d.missing.length > 6 && '…'}</span></> : d.equipment.verifiedUtc ? <><Pill tone="ok">{t('potvrđen')}</Pill><span className="sub">{d.equipment.verifiedBy}, {dt(d.equipment.verifiedUtc)}</span></> : <Pill tone="warn">{t('nije potvrđen')}</Pill> },
              { title: '', render: (d) => can(MANAGE) && <DeviceActions device={d} onEdit={() => setEditing(d.equipment)} onOpen={() => setOpen(d.equipment.id)} /> },
            ]}
          />
        </div>
      )}
      {opened && <DeviceModal view={opened} onClose={() => setOpen(null)} />}
      {editing && <ConnectionModal device={editing} onClose={(id) => { setEditing(null); if (id && !editing.id) setOpen(id) }} />}
    </>
  )
}

function DeviceActions({ device: { equipment: e }, onEdit, onOpen }: { device: EquipmentView; onEdit: () => void; onOpen: () => void }) {
  const run = useRun()
  const remove = async () => {
    if (!(await confirmAction(t('Obrisati uređaj {name}?', { name: e.name })))) throw new Cancelled()
    return api('DELETE', `/equipment/${e.id}`)
  }
  return (
    <div className="row">
      <ActionButton small onClick={onOpen}>{t('Očitaj i proveri')}</ActionButton>
      <ActionButton small onClick={onEdit}>{t('Izmeni')}</ActionButton>
      <ActionButton small danger onClick={() => run(remove, t('Obrisano.'))}>{t('Obriši')}</ActionButton>
    </div>
  )
}

function ConnectionModal({ device, onClose }: { device: Partial<Equipment>; onClose: (id?: number) => void }) {
  const run = useRun()
  const L = useLookups()
  const [target, setTarget] = useState<Equipment['target']>(device.target ?? 'Tank')
  const [protocol, setProtocol] = useState<DeviceProtocol>(device.protocol ?? PROTOCOLS[target][0])
  const choose = (next: Equipment['target']) => { setTarget(next); setProtocol(PROTOCOLS[next][0]) }
  const unit = protocol === 'VeederRoot' ? t('Broj rezervoara na konzoli') : protocol === 'AccuLoad' ? t('Adresa ruke') : t('Adresa jedinice (Unit ID)')
  return (
    <Modal opened onClose={() => onClose()} size={860} title={device.id ? device.name : t('Novi uređaj')}>
      <div className="row pad">
        <NativeSelect label={t('Meri ili pokreće')} value={target} onChange={(e) => choose(e.currentTarget.value as Equipment['target'])} data={Object.entries(TARGET).map(([value, label]) => ({ value, label }))} />
        <NativeSelect label={t('Kojim jezikom uređaj govori')} value={protocol} onChange={(e) => setProtocol(e.currentTarget.value as DeviceProtocol)} data={PROTOCOLS[target].map((value) => ({ value, label: PROTOCOL[value] }))} />
      </div>
      <FieldForm
        key={`${target} ${protocol}`}
        initial={{ ...device, targetId: target === device.target ? device.targetId : null, port: protocol === device.protocol ? device.port : PORT[protocol] }}
        fields={[
          { k: 'name', label: t('Naziv *') },
          ...(target === 'Scale' ? [] : [{ k: 'targetId', label: `${TARGET[target]} *`, type: 'select' as const, options: () => places(L, target) }]),
          { k: 'host', label: t('IP adresa uređaja ili pretvarača *') },
          { k: 'port', label: t('Port'), hint: protocol === 'ModbusTcp' || protocol === 'AccuLoad' ? undefined : t('Za serijski uređaj: port na pretvaraču.'), type: 'number' },
          ...(target === 'Scale' && protocol !== 'ModbusTcp' ? [] : [{ k: 'unitId', label: unit, type: 'number' as const }]),
          ...(protocol === 'VeederRoot' ? [{ k: 'units', label: t('Jedinice na konzoli'), type: 'select' as const, raw: true, required: true, options: () => [['Metric', t('litar, mm, °C')], ['Us', t('galon, inč, °F')]] as [string, string][] }] : []),
          { k: 'pollMs', label: t('Čita na koliko ms'), type: 'number' },
          { k: 'timeoutMs', label: t('Čeka odgovor najviše, ms'), type: 'number' },
          { k: 'active', label: t('U upotrebi'), type: 'check' },
          { k: 'note', label: t('Napomena'), wide: true },
        ]}
        onSubmit={async (values) => {
          const points = target === device.target && protocol === device.protocol ? device.points : []
          const saved = await run(() => api<Equipment>(device.id ? 'PUT' : 'POST', '/equipment' + (device.id ? `/${device.id}` : ''), { ...values, target, protocol, points: points ?? [] }), t('Sačuvano.'))
          if (saved) onClose(saved.id)
        }}
      />
    </Modal>
  )
}
