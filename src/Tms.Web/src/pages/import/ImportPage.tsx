import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Button, FileButton, NativeSelect } from '@mantine/core'
import { api, upload } from '../../api/client'
import type { ImportKindInfo, ImportResult, ImportRow } from '../../api/types'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { language, t } from '../../i18n'
import { PageHeader } from '../../layout/PageHeader'
import type { Tone } from '../../lib/format'
import { useRun } from '../../lib/useRun'

const ACTION: Record<ImportRow['action'], [string, Tone]> = { New: [t('novo'), 'ok'], Update: [t('menja se'), 'info'], Same: [t('isto'), ''], Error: [t('greška'), 'bad'] }

/** Uvoz šifarnika i porudžbina iz Excel-a: prvo pregled, pa upis. Sa greškom se ne upisuje ništa. */
export function ImportPage() {
  const run = useRun()
  const kinds = useQuery({ queryKey: ['import-kinds'], queryFn: () => api<ImportKindInfo[]>('GET', '/import/kinds'), staleTime: Infinity })
  const [selected, setSelected] = useState('')
  const [file, setFile] = useState<File | null>(null)
  const [result, setResult] = useState<ImportResult | null>(null)
  const kind = kinds.data?.find((k) => k.key === selected) ?? kinds.data?.[0]
  const send = async (f: File, apply: boolean) => {
    const r = await run(() => upload<ImportResult>(`/import/${kind!.key}?` + new URLSearchParams({ fileName: f.name, apply: String(apply) }), f), apply ? t('Uvezeno.') : undefined)
    if (r) setResult(r as ImportResult)
  }
  const choose = (f: File | null) => {
    setFile(f)
    setResult(null)
    if (f) void send(f, false)
  }
  const changes = result ? result.new + result.updated : 0
  return (
    <>
      <PageHeader title={t('Uvoz iz tabele')} />
      {!kind ? (
        <PageState queries={[kinds]} />
      ) : (
        <>
          <div className="card">
            <div className="row" style={{ alignItems: 'flex-end' }}>
              <NativeSelect label={t('Šta se uvozi')} value={kind.key} onChange={(e) => { setSelected(e.currentTarget.value); setFile(null); setResult(null) }} data={kinds.data!.map((k) => ({ value: k.key, label: k.title }))} />
              <FileButton key={kind.key} onChange={choose} accept=".xlsx,.csv">
                {(props) => <Button {...props} variant="filled">{t('Izaberi fajl (.xlsx ili .csv)')}</Button>}
              </FileButton>
              <a className="download" href={`/api/import/${kind.key}/template?lang=${language()}`}>{t('Prazna tabela')}</a>
            </div>
            <p className="muted" style={{ margin: '12px 0 0' }}>{t('Prvi red su nazivi kolona. Zapis koji već postoji se menja, a prazno polje ostavlja postojeću vrednost.')}</p>
            <DataTable<ImportKindInfo['fields'][number]>
              rows={kind.fields}
              rowKey={(f) => f.key}
              columns={[{ title: t('Kolona'), render: (f) => <>{f.label}{f.required && ' *'}</> }, { title: t('Šta se upisuje'), render: (f) => f.hint ?? '' }]}
            />
          </div>
          {file && result && (
            <div className="card">
              <h2>{file.name}</h2>
              <p>
                <Pill tone="ok">{t('novih {n}', { n: result.new })}</Pill> <Pill tone="info">{t('izmenjenih {n}', { n: result.updated })}</Pill> <Pill>{t('istih {n}', { n: result.same })}</Pill> {result.errors > 0 && <Pill tone="bad">{t('sa greškom {n}', { n: result.errors })}</Pill>}
              </p>
              {result.ignored.length > 0 && <p className="muted">{t('Kolone koje se ne uvoze: {list}', { list: result.ignored.join(', ') })}</p>}
              {result.applied ? (
                <p>{t('Uvoz je završen.')}</p>
              ) : result.errors > 0 ? (
                <p>{t('Ispravite greške u tabeli i izaberite je ponovo. Dok ima grešaka, ništa se ne upisuje.')}</p>
              ) : changes > 0 ? (
                <ActionButton primary onClick={() => send(file, true)}>{t('Uvezi {n} zapisa', { n: changes })}</ActionButton>
              ) : (
                <p>{t('Sve iz tabele je već upisano.')}</p>
              )}
              <DataTable<ImportRow>
                rows={result.rows}
                rowKey={(r) => r.row}
                columns={[
                  { title: t('Red'), num: true, render: (r) => r.row },
                  { title: t('Zapis'), render: (r) => r.name },
                  { title: t('Ishod'), render: (r) => <Pill tone={ACTION[r.action][1]}>{ACTION[r.action][0]}</Pill> },
                  { title: t('Greške'), render: (r) => r.errors.map((e) => <div key={e}>{e}</div>) },
                ]}
              />
            </div>
          )}
        </>
      )}
    </>
  )
}
