import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Modal } from '@mantine/core'
import { api } from '../../api/client'
import type { CalibrationPreview, Meter, MeterCalibration, MeterView } from '../../api/types'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { Attachments } from '../../components/Attachments'
import { DataTable } from '../../components/DataTable'
import { FieldForm } from '../../components/FieldForm'
import { PageState } from '../../components/PageState'
import { Pill } from '../../components/Pill'
import { RowsEditor } from '../../components/RowsEditor'
import { t } from '../../i18n'
import { PageHeader } from '../../layout/PageHeader'
import { METER_STATE, signed } from '../../lib/balance'
import { dt, fmt } from '../../lib/format'
import { useLookups } from '../../lib/lookups'
import { useRun } from '../../lib/useRun'

type Run = { indicatedL: number | null; referenceL: number | null; flowLpm: number | null; temperatureC: number | null }
const emptyRun: Run = { indicatedL: null, referenceL: null, flowLpm: null, temperatureC: null }

/** Merila protoka: kome rok ističe, koliko je grešilo i koji faktor važi. */
export function MetersPage() {
  const L = useLookups()
  const run = useRun()
  const { can } = useAuth()
  const meters = useQuery({ queryKey: ['meters'], queryFn: () => api<MeterView[]>('GET', '/meters') })
  const [editing, setEditing] = useState<Partial<Meter> | null>(null)
  const [openId, setOpen] = useState<number | null>(null)
  const opened = meters.data?.find((m) => m.meter.id === openId)
  const missing = meters.data ? L.arms.filter((a) => !meters.data.some((m) => m.meter.active && m.meter.armId === a.id)).length : 0
  return (
    <>
      <PageHeader title={t('Merila')} actions={<>
        {can('master.edit') && missing > 0 && <ActionButton onClick={() => run(() => api('POST', '/meters/from-arms'), t('Merila su otvorena.'))}>{t('Otvori merila za {n} ruku bez merila', { n: missing })}</ActionButton>}
        {can('master.edit') && <ActionButton primary onClick={() => setEditing({ active: true, appliedFactor: 1, allowedErrorPercent: 0.3, allowedSpreadPercent: 0.1, intervalMonths: 12, warnDays: 30 })}>{t('Novo merilo')}</ActionButton>}
      </>} />
      {meters.data ? (
        <div className="card">
          <DataTable<MeterView>
            rows={meters.data}
            rowKey={(m) => m.meter.id}
            columns={[
              { title: t('Merilo'), render: (m) => <><button type="button" className="link" onClick={() => setOpen(m.meter.id)}>{m.meter.name}</button><span className="sub">{[m.bay, m.arm].filter(Boolean).join(' · ')}</span></> },
              { title: t('Stanje'), render: (m) => <Pill tone={METER_STATE[m.state][1]}>{METER_STATE[m.state][0]}</Pill> },
              { title: t('Važi do'), render: (m) => <>{m.dueDay ?? '–'}{m.daysLeft != null && <span className="sub">{m.daysLeft >= 0 ? t('još {n} dana', { n: m.daysLeft }) : t('pre {n} dana', { n: -m.daysLeft })}</span>}</> },
              { title: t('Faktor'), num: true, render: (m) => fmt(m.meter.appliedFactor, 5) },
              { title: t('Zatečena greška %'), num: true, render: (m) => signed(m.last?.errorPercent, 3) },
              { title: t('Prošlo od baždarenja L15'), num: true, render: (m) => fmt(m.volumeSinceL) },
              { title: '', render: (m) => can('master.edit') && <ActionButton small onClick={() => setEditing(m.meter)}>{t('Izmeni')}</ActionButton> },
            ]}
          />
        </div>
      ) : (
        <PageState queries={[meters]} />
      )}
      {opened && <MeterModal view={opened} onClose={() => setOpen(null)} />}
      {editing && (
        <Modal opened onClose={() => setEditing(null)} size={860} title={editing.id ? editing.name : t('Novo merilo')}>
          <FieldForm
            initial={editing}
            fields={[
              { k: 'name', label: t('Naziv *') },
              { k: 'armId', label: t('Ruka ili istovarno mesto'), type: 'select', options: () => L.arms.map((a) => [a.id, a.name ?? '']) },
              { k: 'manufacturer', label: t('Proizvođač') },
              { k: 'serialNumber', label: t('Serijski broj') },
              { k: 'appliedFactor', label: t('Faktor u računaru protoka'), type: 'number' },
              { k: 'allowedErrorPercent', label: t('Dozvoljena greška, %'), type: 'number' },
              { k: 'allowedSpreadPercent', label: t('Dozvoljeno rasipanje između točenja, %'), type: 'number' },
              { k: 'intervalMonths', label: t('Baždari se na koliko meseci'), hint: t('0: bez roka.'), type: 'number' },
              { k: 'intervalVolumeL', label: t('Ili posle koliko litara'), hint: t('0: bez ograničenja.'), type: 'number' },
              { k: 'warnDays', label: t('Upozori koliko dana pre roka'), type: 'number' },
              { k: 'blockWhenExpired', label: t('Bez važećeg baždarenja nema točenja'), type: 'check' },
              { k: 'active', label: t('U upotrebi'), type: 'check' },
              { k: 'note', label: t('Napomena'), wide: true },
            ]}
            onSubmit={async (values) => { if (await run(() => api(editing.id ? 'PUT' : 'POST', '/meters' + (editing.id ? `/${editing.id}` : ''), values), t('Sačuvano.'))) setEditing(null) }}
          />
        </Modal>
      )}
    </>
  )
}

function MeterModal({ view, onClose }: { view: MeterView; onClose: () => void }) {
  const { can } = useAuth()
  const [adding, setAdding] = useState(false)
  const [files, setFiles] = useState<number | null>(null)
  const list = useQuery({ queryKey: ['meters', view.meter.id, 'calibrations'], queryFn: () => api<MeterCalibration[]>('GET', `/meters/${view.meter.id}/calibrations`) })
  return (
    <Modal opened onClose={onClose} size={1060} title={view.meter.name}>
      <p className="muted">{[view.bay, view.arm, view.meter.manufacturer, view.meter.serialNumber].filter(Boolean).join(' · ')}</p>
      {adding ? (
        <CalibrationForm meter={view.meter} onDone={() => setAdding(false)} />
      ) : (
        <>
          {can('quality.manage') && <ActionButton primary onClick={() => setAdding(true)}>{t('Upiši baždarenje')}</ActionButton>}
          {list.data ? (
            <DataTable<MeterCalibration>
              rows={list.data}
              rowKey={(c) => c.id}
              columns={[
                { title: t('Vreme'), render: (c) => dt(c.atUtc) },
                { title: t('Ishod'), render: (c) => <Pill tone={c.passed ? 'ok' : 'bad'}>{c.passed ? t('Ispravno') : t('Neispravno')}</Pill> },
                { title: t('Zatečena greška %'), num: true, render: (c) => signed(c.errorPercent, 3) },
                { title: t('Rasipanje %'), num: true, render: (c) => fmt(c.spreadPercent, 3) },
                { title: t('Faktor pre → posle'), num: true, render: (c) => `${fmt(c.factorBefore, 5)} → ${fmt(c.factorAfter, 5)}` },
                { title: t('Uticaj greške L15'), num: true, render: (c) => <>{signed(c.effectL)}<span className="sub">{t('na {l} L', { l: fmt(c.volumeSinceL) })}</span></> },
                { title: t('Važi do'), render: (c) => c.validUntil ?? '–' },
                { title: t('Uverenje'), render: (c) => <>{c.certificateNumber ?? '–'}<span className="sub">{c.performedBy}</span></> },
                { title: '', render: (c) => <ActionButton small onClick={() => setFiles(files === c.id ? null : c.id)}>{t('Fajlovi')}</ActionButton> },
              ]}
            />
          ) : (
            <PageState queries={[list]} />
          )}
          {files !== null && <Attachments entityType="MeterCalibration" entityId={files} />}
        </>
      )}
    </Modal>
  )
}

function CalibrationForm({ meter, onDone }: { meter: Meter; onDone: () => void }) {
  const run = useRun()
  const [now] = useState(() => new Date().toISOString())
  const [rows, setRows] = useState<Run[]>([emptyRun, emptyRun, emptyRun])
  const runs = rows.filter((r) => r.indicatedL && r.referenceL)
  const preview = useQuery({ queryKey: ['meters', meter.id, 'preview', JSON.stringify(runs)], enabled: runs.length > 0, queryFn: () => api<CalibrationPreview>('POST', `/meters/${meter.id}/calibrations/preview`, { runs }) })
  return (
    <FieldForm
      initial={{ kind: 'Proving', atUtc: now }}
      fields={[
        { k: 'kind', label: t('Vrsta'), type: 'select', raw: true, required: true, options: () => [['Proving', t('Provera na terminalu')], ['Verification', t('Zvanično overavanje')]] },
        { k: 'atUtc', label: t('Kada'), type: 'date' },
        { k: 'certificateNumber', label: t('Broj uverenja') },
        { k: 'performedBy', label: t('Ko je radio') },
        { k: 'factorAfter', label: t('Novi faktor u računaru protoka'), hint: t('Prazno: izračunat faktor.'), type: 'number', nullable: true },
        { k: 'validUntil', label: t('Važi do'), hint: t('Prazno: po roku merila.'), type: 'day' },
        { k: 'note', label: t('Napomena'), wide: true },
      ]}
      submitLabel={t('Upiši baždarenje')}
      onSubmit={async (values) => { if (await run(() => api('POST', `/meters/${meter.id}/calibrations`, { ...values, runs }), t('Baždarenje je upisano.'))) onDone() }}
    >
      <h3>{t('Probna točenja')}</h3>
      <RowsEditor<Run>
        rows={rows}
        onChange={setRows}
        create={() => emptyRun}
        addLabel={t('Dodaj točenje')}
        fields={[
          { k: 'indicatedL', label: t('Pokazalo merilo, L') },
          { k: 'referenceL', label: t('Stvarno (etalon), L') },
          { k: 'flowLpm', label: t('Protok, L/min') },
          { k: 'temperatureC', label: t('Temperatura, °C') },
        ]}
      />
      {preview.data && runs.length > 0 && (
        <p className="notice-line">
          <Pill tone={preview.data.withinLimits ? 'ok' : 'bad'}>{preview.data.withinLimits ? t('U granicama') : t('Van granica')}</Pill>{' '}
          {t('Greška {error} %, rasipanje {spread} %, predloženi faktor {factor}.', { error: signed(preview.data.errorPercent, 3), spread: fmt(preview.data.spreadPercent, 3), factor: fmt(preview.data.suggestedFactor, 5) })}
        </p>
      )}
    </FieldForm>
  )
}
