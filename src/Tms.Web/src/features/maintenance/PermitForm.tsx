import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Modal, Textarea } from '@mantine/core'
import { api } from '../../api/client'
import { FieldForm } from '../../components/FieldForm'
import { PageState } from '../../components/PageState'
import { t } from '../../i18n'
import { useLookups } from '../../lib/lookups'
import { useRun } from '../../lib/useRun'
import { lines, placeKey, placeOptions, readPlaces } from './labels'
import type { PermitType, PermitView, WorkOrderView, WorkPermit } from './types'

/** Zahtev za dozvolu, nov ili ispravka zahteva koji još čeka odobrenje. */
export function PermitForm({ permit, onClose }: { permit: Partial<WorkPermit>; onClose: (id?: number) => void }) {
  const run = useRun()
  const L = useLookups()
  const types = useQuery({ queryKey: ['work-permits', 'types'], queryFn: () => api<PermitType[]>('GET', '/work-permits/types') })
  const orders = useQuery({ queryKey: ['maintenance', 'orders', false], queryFn: () => api<WorkOrderView[]>('GET', '/maintenance/orders?open=true') })
  const [points, setPoints] = useState((permit.isolations ?? []).map((i) => (i.method ? `${i.point} | ${i.method}` : i.point)).join('\n'))
  const [start] = useState(() => ({ from: new Date().toISOString(), to: new Date(Date.now() + 8 * 3600000).toISOString() }))
  const usable = (types.data ?? []).filter((x) => x.active || x.id === permit.typeId)
  return (
    <Modal opened onClose={() => onClose()} size={860} title={permit.number ?? t('Nova dozvola')}>
      {!types.data || !orders.data ? <PageState queries={[types, orders]} /> : usable.length === 0 ? <p>{t('Nema vrsta dozvola. Najpre ih unesite na strani „Vrste dozvola“.')}</p> : (
        <FieldForm
          submitLabel={permit.id ? t('Sačuvaj') : t('Zatraži dozvolu')}
          initial={{ typeId: null, validFromUtc: start.from, validToUtc: start.to, ...permit, places: (permit.places ?? []).map(placeKey).join(',') }}
          fields={[
            { k: 'typeId', label: t('Vrsta dozvole *'), type: 'select', required: true, options: () => usable.map((x) => [x.id, x.name]) },
            { k: 'workOrderId', label: t('Radni nalog'), type: 'select', options: () => orders.data.map((o) => [o.order.id, `${o.order.number} · ${o.order.title}`]) },
            { k: 'work', label: t('Opis radova *'), wide: true },
            { k: 'location', label: t('Mesto rada *') },
            { k: 'places', label: t('Zatvoriti za nova točenja'), type: 'multi', list: true, options: placeOptions(L) },
            { k: 'contractor', label: t('Izvođač') },
            { k: 'responsible', label: t('Odgovorno lice') },
            { k: 'validFromUtc', label: t('Važi od *'), type: 'date' },
            { k: 'validToUtc', label: t('Važi do *'), type: 'date' },
            { k: 'note', label: t('Napomena'), wide: true },
          ]}
          onSubmit={async (v) => {
            const isolations = lines(points).map((line) => { const [point, method] = line.split('|'); return { point: point.trim(), method: method?.trim() || null } })
            const saved = await run(() => api<PermitView>(permit.id ? 'PUT' : 'POST', '/work-permits' + (permit.id ? `/${permit.id}` : ''), { version: permit.version ?? 0, typeId: v.typeId, workOrderId: v.workOrderId, work: v.work, location: v.location, places: readPlaces(v.places), contractor: v.contractor, responsible: v.responsible, validFromUtc: v.validFromUtc, validToUtc: v.validToUtc, isolations, note: v.note }), t('Sačuvano.'))
            if (saved) onClose(saved.permit.id)
          }}
        >
          <Textarea label={t('Tačke isključenja energije')} description={t('Jedna u redu, npr. „Pumpa P-01 | prekidač isključen i zaključan“.')} autosize minRows={2} value={points} onChange={(e) => setPoints(e.currentTarget.value)} />
        </FieldForm>
      )}
    </Modal>
  )
}
