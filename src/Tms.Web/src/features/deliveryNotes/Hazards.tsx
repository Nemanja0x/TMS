import { useState } from 'react'
import { Modal } from '@mantine/core'
import { useQuery } from '@tanstack/react-query'
import { api } from '../../api/client'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { FieldForm } from '../../components/FieldForm'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { t } from '../../i18n'
import { dt } from '../../lib/format'
import { useRun } from '../../lib/useRun'
import type { HazardView } from './types'
import { hazardWords } from './words'

/** Opasna roba po proizvodu: unosi je i potvrđuje terminal, program ništa ne pretpostavlja. */
export function Hazards() {
  const run = useRun()
  const may = useAuth().can('compliance.manage')
  const list = useQuery({ queryKey: ['delivery-notes', 'hazards'], queryFn: () => api<HazardView[]>('GET', '/delivery-notes/hazards') })
  const [edit, setEdit] = useState<HazardView | null>(null)
  if (!list.data) return <PageState queries={[list]} />
  return (
    <div className="card">
      <p className="muted pad">{t('Podatke upišite iz bezbednosnog lista ili propisa i potvrdite ih. TMS ih ne zaključuje sam. Opasna roba bez potvrđenih podataka zaustavlja slanje otpremnice.')}</p>
      <DataTable<HazardView>
        rows={list.data}
        rowKey={(v) => (v.hazard.productId ? 'p' + v.hazard.productId : 'm' + v.hazard.materialId)}
        columns={[
          { title: t('Roba'), render: (v) => <>{v.name}<span className="sub">{v.code}</span></> },
          { title: t('Opasna roba'), render: ({ hazard: { data } }) => (data.hazardous === null ? <Pill tone="warn">{t('nije rečeno')}</Pill> : data.hazardous ? <><Pill tone="info">{t('opasna')}</Pill><span className="sub">{hazardWords(data)}</span></> : t('nije opasna')) },
          { title: t('Potvrda'), render: ({ hazard: h }) => <>{h.data.confirmed ? <Pill tone="ok">{t('potvrđeno')}</Pill> : h.data.hazardous === null ? '–' : <Pill tone="warn">{t('nije potvrđeno')}</Pill>}{h.confirmedUtc && <span className="sub">{[dt(h.confirmedUtc), h.confirmedBy].filter(Boolean).join(', ')}</span>}{h.example && <span className="sub">{t('PRIMER, proverite pre potvrde')}</span>}</> },
          { title: t('Izvor podatka'), render: (v) => v.hazard.source ?? '–' },
          { title: '', render: (v) => may && <ActionButton small primary={v.used && !v.hazard.data.confirmed} onClick={() => setEdit(v)}>{v.hazard.data.hazardous === null ? t('Upiši') : t('Izmeni')}</ActionButton> },
        ]}
      />
      {edit && (
        <Modal opened onClose={() => setEdit(null)} size={760} title={t('Opasna roba: {name}', { name: edit.name })}>
          <FieldForm
            initial={{ ...edit.hazard.data, source: edit.hazard.source, hazardous: edit.hazard.data.hazardous === null ? null : edit.hazard.data.hazardous ? 'yes' : 'no' }}
            fields={[
              { k: 'hazardous', label: t('Da li je roba opasna za prevoz'), type: 'select', raw: true, options: () => [['yes', t('Da')], ['no', t('Ne')]] },
              { k: 'unNumber', label: t('UN broj'), hint: t('4 cifre') },
              { k: 'shippingName', label: t('Naziv za prevoz'), hint: t('zvaničan naziv uz UN broj') },
              { k: 'hazardClass', label: t('Klasa opasnosti') },
              { k: 'packingGroup', label: t('Ambalažna grupa'), type: 'select', raw: true, options: () => [['I', 'I'], ['II', 'II'], ['III', 'III'], ['-', t('nema')]] },
              { k: 'tunnelCode', label: t('Kod tunela'), hint: t('crta ako ga nema; ne šalje se portalu') },
              { k: 'hazardNumber', label: t('Broj opasnosti'), hint: t('sa table na vozilu, nije obavezan') },
              { k: 'source', label: t('Izvor podatka'), hint: t('npr. bezbednosni list i datum'), wide: true },
              { k: 'confirmed', label: t('Proverio sam i potvrđujem podatke'), type: 'check' },
            ]}
            onSubmit={async ({ source, hazardous, ...data }) => {
              const h = edit.hazard
              const body = { productId: h.productId, materialId: h.materialId, version: h.version, source, data: { ...data, hazardous: hazardous ? hazardous === 'yes' : null } }
              if (await run(() => api('PUT', '/delivery-notes/hazards', body), t('Sačuvano.'))) setEdit(null)
            }}
          />
        </Modal>
      )}
    </div>
  )
}
