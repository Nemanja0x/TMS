import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Modal } from '@mantine/core'
import { api } from '../../api/client'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { FieldForm } from '../../components/FieldForm'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { t } from '../../i18n'
import { nm, useLookups } from '../../lib/lookups'
import { Cancelled, confirmAction } from '../../lib/prompts'
import { terminalDay, useTerminal } from '../../lib/terminal'
import { useRun } from '../../lib/useRun'
import { MANAGE, TEST } from './labels'
import type { OverfillTest, TestStatus, TestsView } from './types'

export function TestsTab() {
  const { can } = useAuth()
  const L = useLookups()
  const run = useRun()
  const view = useQuery({ queryKey: ['tank-watch', 'tests'], queryFn: () => api<TestsView>('GET', '/tank-watch/tests') })
  const [adding, setAdding] = useState<number | null>(null)
  if (!view.data) return <PageState queries={[view]} />
  const remove = async (x: OverfillTest) => {
    if (!(await confirmAction(t('Obrisati pogrešno upisanu probu za rezervoar {name}?', { name: nm(L.tanks, x.tankId) })))) throw new Cancelled()
    return api('DELETE', `/tank-watch/tests/${x.id}`)
  }
  return (
    <div className="grid">
      <div className="card">
        <h2>{t('Probe zaštite od prepunjavanja')}</h2>
        <p className="muted">{t('Probu rade ljudi na opremi. Ovde se čuva zapis i prati rok koji sami unesete.')}</p>
        <DataTable<TestStatus>
          rows={view.data.tanks}
          rowKey={(x) => x.tankId}
          columns={[
            { title: t('Rezervoar'), render: (x) => x.tank },
            { title: t('Stanje'), render: (x) => <Pill tone={TEST[x.state][1]}>{TEST[x.state][0]}</Pill> },
            { title: t('Poslednja proba'), render: (x) => x.last ? <>{x.last.doneOn}<span className="sub">{x.last.doneBy}</span></> : '–' },
            { title: t('Sledeći rok'), render: (x) => x.last?.nextDue ? <>{x.last.nextDue}{x.daysLeft !== null && <span className="sub">{x.daysLeft < 0 ? t('kasni {n} dana', { n: -x.daysLeft }) : t('još {n} dana', { n: x.daysLeft })}</span>}</> : x.last ? t('rok nije unet') : '–' },
            { title: '', render: (x) => can(MANAGE) && <ActionButton small onClick={() => setAdding(x.tankId)}>{t('Upiši probu')}</ActionButton> },
          ]}
        />
      </div>
      <div className="card">
        <h2>{t('Sve probe')}</h2>
        <DataTable<OverfillTest>
          rows={view.data.tests}
          rowKey={(x) => x.id}
          columns={[
            { title: t('Datum'), render: (x) => x.doneOn },
            { title: t('Rezervoar'), render: (x) => nm(L.tanks, x.tankId) },
            { title: t('Rezultat'), render: (x) => <Pill tone={x.result === 'Passed' ? 'ok' : 'bad'}>{x.result === 'Passed' ? t('prošla') : t('nije prošla')}</Pill> },
            { title: t('Ko je probao'), render: (x) => x.doneBy },
            { title: t('Šta je probano'), render: (x) => <>{x.device ?? '–'}<span className="sub">{x.note}</span></> },
            { title: '', render: (x) => can(MANAGE) && <ActionButton small danger onClick={() => run(() => remove(x), t('Obrisano.'))}>{t('Obriši')}</ActionButton> },
          ]}
        />
      </div>
      {adding !== null && <TestModal tankId={adding} onClose={() => setAdding(null)} />}
    </div>
  )
}

function TestModal({ tankId, onClose }: { tankId: number; onClose: () => void }) {
  const run = useRun()
  const L = useLookups()
  const terminal = useTerminal()
  return (
    <Modal opened onClose={onClose} title={t('Proba zaštite, rezervoar {name}', { name: nm(L.tanks, tankId) })}>
      <FieldForm
        initial={{ tankId, doneOn: terminalDay(terminal.data?.timeZone), result: 'Passed' }}
        fields={[
          { k: 'doneOn', label: t('Datum *'), type: 'day' },
          { k: 'doneBy', label: t('Ko je probao *') },
          { k: 'result', label: t('Rezultat'), type: 'select', raw: true, required: true, options: () => [['Passed', t('prošla')], ['Failed', t('nije prošla')]] },
          { k: 'nextDue', label: t('Sledeći rok'), type: 'day' },
          { k: 'device', label: t('Šta je probano'), wide: true },
          { k: 'note', label: t('Napomena'), wide: true },
        ]}
        onSubmit={async (values) => { if (await run(() => api('POST', '/tank-watch/tests', values), t('Sačuvano.'))) onClose() }}
      />
    </Modal>
  )
}
