import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Modal, NativeSelect } from '@mantine/core'
import { api } from '../../api/client'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { FieldForm } from '../../components/FieldForm'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { t } from '../../i18n'
import { useLookups } from '../../lib/lookups'
import { Cancelled, confirmAction } from '../../lib/prompts'
import { useRun } from '../../lib/useRun'
import { Files } from './Files'
import { ASSET, FROM_MASTER, MANAGE, placeKey, placeOptions, PLAN, readPlaces } from './labels'
import type { AssetKind, AssetView, FaultChoice, MaintenanceAsset } from './types'

/** Spisak opreme koja se održava. */
export function AssetsTab() {
  const run = useRun()
  const { can } = useAuth()
  const [editing, setEditing] = useState<Partial<MaintenanceAsset> | null>(null)
  const assets = useQuery({ queryKey: ['maintenance', 'assets'], queryFn: () => api<AssetView[]>('GET', '/maintenance/assets') })
  const remove = async (a: MaintenanceAsset) => {
    if (!(await confirmAction(t('Obrisati opremu {name}?', { name: a.name })))) throw new Cancelled()
    return api('DELETE', `/maintenance/assets/${a.id}`)
  }
  return (
    <div className="card">
      {can(MANAGE) && <div className="row pad"><ActionButton primary onClick={() => setEditing({ kind: 'Pump', active: true, affects: [] })}>{t('Nova oprema')}</ActionButton><ActionButton onClick={() => run(() => api<{ added: number }>('POST', '/maintenance/assets/from-master'), (r) => t('Dodato opreme: {n}.', { n: r.added }))}>{t('Dodaj rezervoare, ruke, merila i uređaje')}</ActionButton></div>}
      {!assets.data ? <PageState queries={[assets]} /> : (
        <DataTable<AssetView>
          rows={assets.data}
          rowKey={(v) => v.asset.id}
          rowClass={(v) => (v.asset.active ? undefined : 'dim')}
          columns={[
            { title: t('Oprema'), render: ({ asset: a }) => <><button type="button" className="link" onClick={() => setEditing(a)}>{a.name}</button><span className="sub">{ASSET[a.kind]}{a.location && ` · ${a.location}`}</span></> },
            { title: t('Stanje'), render: (v) => <>{v.closed ? <Pill tone="bad">{t('van rada')}</Pill> : v.openOrders > 0 ? <Pill tone="warn">{t('ima otvoren nalog')}</Pill> : <Pill tone="ok">{t('u redu')}</Pill>}{v.openOrder && <span className="sub">{v.openOrder}</span>}</> },
            { title: t('Pregledi'), render: (v) => v.worst ? <Pill tone={PLAN[v.worst][1]}>{PLAN[v.worst][0]}</Pill> : '–' },
            { title: t('Proizvođač'), render: ({ asset: a }) => <>{a.manufacturer ?? '–'}<span className="sub">{a.model}</span></> },
            { title: t('Serijski broj'), render: ({ asset: a }) => a.serialNumber ?? '–' },
            { title: t('Od nje zavisi'), render: (v) => v.places.join(', ') || '–' },
            { title: '', render: ({ asset: a }) => can(MANAGE) && <ActionButton small danger onClick={() => run(() => remove(a), t('Obrisano.'))}>{t('Obriši')}</ActionButton> },
          ]}
        />
      )}
      {editing && <AssetModal asset={editing} onClose={() => setEditing(null)} />}
    </div>
  )
}

function AssetModal({ asset, onClose }: { asset: Partial<MaintenanceAsset>; onClose: () => void }) {
  const run = useRun()
  const L = useLookups()
  const { can } = useAuth()
  const [kind, setKind] = useState<AssetKind>(asset.kind ?? 'Pump')
  const master = FROM_MASTER.includes(kind)
  const choices = useQuery({ queryKey: ['maintenance', 'choices'], queryFn: () => api<FaultChoice[]>('GET', '/maintenance/choices'), enabled: master && !asset.id })
  return (
    <Modal opened onClose={onClose} size={800} title={asset.id ? asset.name : t('Nova oprema')}>
      {!asset.id && <div className="row pad"><NativeSelect label={t('Vrsta')} value={kind} onChange={(e) => setKind(e.currentTarget.value as AssetKind)} data={Object.entries(ASSET).map(([value, label]) => ({ value, label }))} /></div>}
      {can(MANAGE) ? (
        <FieldForm
          key={`${kind} ${choices.data?.length ?? 0}`}
          initial={{ ...asset, affects: (asset.affects ?? []).map(placeKey).join(',') }}
          fields={[
            ...(master && !asset.id ? [{ k: 'targetId', label: `${ASSET[kind]} *`, type: 'select' as const, options: () => (choices.data ?? []).filter((c) => c.kind === kind && c.assetId === null).map((c): [number, string] => [c.targetId!, c.name]) }] : []),
            { k: 'name', label: master ? t('Naziv') : t('Naziv *') },
            { k: 'location', label: t('Mesto') },
            { k: 'manufacturer', label: t('Proizvođač') },
            { k: 'model', label: t('Model') },
            { k: 'serialNumber', label: t('Serijski broj') },
            { k: 'installedOn', label: t('Ugrađeno'), type: 'day' },
            { k: 'affects', label: t('Šta još staje kada ona stoji'), hint: master ? t('Mesto na kom se oprema nalazi već se računa.') : undefined, type: 'multi', list: true, options: placeOptions(L) },
            { k: 'active', label: t('U upotrebi'), type: 'check' },
            { k: 'note', label: t('Napomena'), wide: true },
          ]}
          onSubmit={async (v) => { if (await run(() => api(asset.id ? 'PUT' : 'POST', '/maintenance/assets' + (asset.id ? `/${asset.id}` : ''), { ...v, kind, affects: readPlaces(v.affects) }), t('Sačuvano.'))) onClose() }}
        />
      ) : <p>{[asset.manufacturer, asset.model, asset.serialNumber, asset.note].filter(Boolean).join(' · ') || '–'}</p>}
      {asset.id && <Files entityType="MaintenanceAsset" entityId={asset.id} />}
    </Modal>
  )
}
