import { useQuery } from '@tanstack/react-query'
import { Button, FileButton } from '@mantine/core'
import { api, upload } from '../../api/client'
import type { Attachment } from '../../api/types'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { t } from '../../i18n'
import { dt, fmt } from '../../lib/format'
import { Cancelled, confirmAction } from '../../lib/prompts'
import { useRun } from '../../lib/useRun'
import { MANAGE, REPORT } from './labels'

/** Dokumenta opreme i fotografije uz nalog. Isti fajlovi kao drugde, samo sa pravom za održavanje. */
export function Files({ entityType, entityId }: { entityType: 'MaintenanceAsset' | 'WorkOrder'; entityId: number }) {
  const run = useRun()
  const { can } = useAuth()
  const files = useQuery({ queryKey: ['attachments', entityType, entityId], queryFn: () => api<Attachment[]>('GET', `/attachments?entityType=${entityType}&entityId=${entityId}`) })
  const add = (file: File | null) => file && void run(() => upload('/maintenance/files?' + new URLSearchParams({ entityType, entityId: String(entityId), fileName: file.name }), file), t('Fajl je dodat.'))
  const remove = async (a: Attachment) => {
    if (!(await confirmAction(t('Obrisati fajl {name}?', { name: a.fileName })))) throw new Cancelled()
    return api('DELETE', `/maintenance/files/${a.id}`)
  }
  return (
    <>
      <h3>{t('Dokumenta i fotografije')}</h3>
      {(files.data?.length ?? 0) > 0 && (
        <DataTable<Attachment>
          rows={files.data ?? []}
          rowKey={(a) => a.id}
          columns={[
            { title: t('Fajl'), render: (a) => <a href={`/api/attachments/${a.id}/content`}>{a.fileName}</a> },
            { title: t('Veličina kB'), num: true, render: (a) => fmt(a.sizeBytes / 1024, 1) },
            { title: t('Dodato'), render: (a) => <>{dt(a.uploadedUtc)}<span className="sub">{a.uploadedBy}</span></> },
            { title: '', render: (a) => can(MANAGE) && <ActionButton small danger onClick={() => run(() => remove(a), t('Obrisano.'))}>{t('Obriši')}</ActionButton> },
          ]}
        />
      )}
      {(can(MANAGE) || can(REPORT)) && <FileButton onChange={add} accept="application/pdf,image/png,image/jpeg">{(props) => <Button {...props} variant="default" size="compact-sm">{t('Dodaj fajl (PDF, PNG, JPEG)')}</Button>}</FileButton>}
    </>
  )
}
