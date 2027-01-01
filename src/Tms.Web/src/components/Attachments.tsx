import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Button, Checkbox, FileButton, NativeSelect } from '@mantine/core'
import { api, upload } from '../api/client'
import type { Attachment, AttachmentKind } from '../api/types'
import { useAuth } from '../auth/context'
import { t } from '../i18n'
import { dt, fmt } from '../lib/format'
import { Cancelled, confirmAction } from '../lib/prompts'
import { useRun } from '../lib/useRun'
import { ActionButton } from './ActionButton'
import { DataTable } from './DataTable'

const KINDS: [AttachmentKind, string][] = [
  ['QualityCertificate', t('Izveštaj o kvalitetu')],
  ['SafetyDataSheet', t('Bezbednosni list')],
  ['Other', t('Ostalo')],
]

/** Fajlovi uz jedan zapis: spisak, dodavanje i brisanje. */
export function Attachments({ entityType, entityId }: { entityType: 'Tank' | 'Material' | 'QualityTest' | 'MeterCalibration' | 'Credential' | 'BioLot'; entityId: number }) {
  const run = useRun()
  const { can } = useAuth()
  const [kind, setKind] = useState<AttachmentKind>('QualityCertificate')
  const [withDelivery, setWithDelivery] = useState(true)
  const files = useQuery({ queryKey: ['attachments', entityType, entityId], queryFn: () => api<Attachment[]>('GET', `/attachments?entityType=${entityType}&entityId=${entityId}`) })
  const add = (file: File | null) =>
    file && void run(() => upload('/attachments?' + new URLSearchParams({ entityType, entityId: String(entityId), kind, withDelivery: String(withDelivery), fileName: file.name }), file), t('Fajl je dodat.'))
  const remove = (a: Attachment) =>
    run(async () => {
      if (!(await confirmAction(t('Obrisati fajl {name}?', { name: a.fileName })))) throw new Cancelled()
      return api('DELETE', `/attachments/${a.id}`)
    }, t('Obrisano.'))
  return (
    <>
      <DataTable<Attachment>
        rows={files.data ?? []}
        rowKey={(a) => a.id}
        columns={[
          { title: t('Fajl'), render: (a) => <a href={`/api/attachments/${a.id}/content`}>{a.fileName}</a> },
          { title: t('Vrsta'), render: (a) => KINDS.find(([k]) => k === a.kind)?.[1] },
          { title: t('Veličina kB'), num: true, render: (a) => fmt(a.sizeBytes / 1024, 1) },
          { title: t('Ide uz otpremu'), render: (a) => (a.withDelivery ? t('da') : t('ne')) },
          { title: t('Dodato'), render: (a) => <>{dt(a.uploadedUtc)}<span className="sub">{a.uploadedBy}</span></> },
          { title: '', render: (a) => can('quality.manage') && <ActionButton small danger onClick={() => remove(a)}>{t('Obriši')}</ActionButton> },
        ]}
      />
      {can('quality.manage') && (
        <div className="row" style={{ marginTop: 10 }}>
          <NativeSelect aria-label={t('Vrsta fajla')} value={kind} onChange={(e) => setKind(e.currentTarget.value as AttachmentKind)} data={KINDS.map(([value, label]) => ({ value, label }))} />
          <Checkbox label={t('Priloži uz dokumenta otpreme')} checked={withDelivery} onChange={(e) => setWithDelivery(e.currentTarget.checked)} />
          <FileButton onChange={add} accept="application/pdf,image/png,image/jpeg">
            {(props) => <Button {...props}>{t('Dodaj fajl (PDF, PNG, JPEG)')}</Button>}
          </FileButton>
        </div>
      )}
    </>
  )
}
