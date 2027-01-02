import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Modal } from '@mantine/core'
import { api } from '../../api/client'
import { useAuth } from '../../auth/context'
import { ActionButton } from '../../components/ActionButton'
import { DataTable } from '../../components/DataTable'
import { FieldForm } from '../../components/FieldForm'
import { PageState } from '../../components/PageState'
import { t } from '../../i18n'
import { fmt } from '../../lib/format'
import { useLookups } from '../../lib/lookups'
import { useRun } from '../../lib/useRun'
import { MANAGE, type PlanSettings, type SupplyRule } from './types'

/** Pretpostavke plana i nabavka po robi. Početne vrednosti su primeri. */
export function SettingsTab() {
  const { can } = useAuth()
  const run = useRun()
  const L = useLookups()
  const query = useQuery({ queryKey: ['planning', 'settings'], queryFn: () => api<PlanSettings>('GET', '/planning/settings') })
  const [editing, setEditing] = useState<Partial<SupplyRule> | null>(null)
  if (!query.data) return <PageState queries={[query]} />
  const { settings, rules } = query.data
  const stored = [...new Set(L.tanks.map((k) => k.materialId))]
  const name = (id?: number) => L.materials.find((m) => m.id === id)?.name ?? ''
  return (
    <>
      <div className="card">
        <h2>{t('Nabavka po robi')}</h2>
        <p className="muted">{t('Bez roka isporuke se ne računa do kada treba naručiti.')}</p>
        <DataTable rows={stored} rowKey={(id) => id} columns={[
          { title: t('Roba'), render: (id) => name(id) },
          { title: t('Rok isporuke, dana'), num: true, render: (id) => fmt(rules.find((r) => r.materialId === id)?.leadDays) },
          { title: t('Sigurnosna zaliha L'), num: true, render: (id) => { const v = rules.find((r) => r.materialId === id)?.safetyStockL; return v == null ? t('po danima') : fmt(v) } },
          { title: t('Jedna isporuka L'), num: true, render: (id) => fmt(rules.find((r) => r.materialId === id)?.lotL) },
          { title: t('Napomena'), render: (id) => rules.find((r) => r.materialId === id)?.note ?? '' },
          { title: '', render: (id) => can(MANAGE) && <ActionButton small onClick={() => setEditing(rules.find((r) => r.materialId === id) ?? { id: 0, version: 0, materialId: id })}>{t('Izmeni')}</ActionButton> },
        ]} />
      </div>
      <div className="card">
        <h2>{t('Pretpostavke plana')}</h2>
        <p className="muted">{t('Početne vrednosti su primeri; upišite one koje važe na vašem terminalu.')}</p>
        {can(MANAGE) ? (
          <FieldForm initial={settings} onSubmit={async (v) => { await run(() => api('PUT', '/planning/settings', v), t('Sačuvano, plan je ponovo izračunat.')) }} fields={[
            { k: 'horizonDays', label: t('Dana unapred'), type: 'number' },
            { k: 'historyDays', label: t('Dana istorije'), type: 'number' },
            { k: 'recalculateMinutes', label: t('Ponovni račun, min'), type: 'number' },
            { k: 'safetyDays', label: t('Sigurnosna zaliha, dana prosečne otpreme'), type: 'number' },
            { k: 'coverDays', label: t('Porudžbina pokriva, dana'), type: 'number' },
            { k: 'serviceMinutes', label: t('Vozilo na ostrvu, min'), type: 'number' },
            { k: 'railHours', label: t('Pretakanje kompozicije, h'), type: 'number' },
            { k: 'transferM3h', label: t('Protok prepumpavanja, m3/h'), type: 'number' },
            { k: 'peoplePerDay', label: t('Ljudi na dan'), type: 'number', nullable: true },
            { k: 'vehiclesPerPerson', label: t('Vozila po čoveku na dan'), type: 'number', nullable: true },
          ]} />
        ) : <p>{t('Za izmenu je potrebno pravo za planiranje.')}</p>}
      </div>
      {editing && (
        <Modal opened onClose={() => setEditing(null)} title={name(editing.materialId)}>
          <FieldForm initial={editing} onSubmit={async (v) => { if (await run(() => api('PUT', '/planning/rules', v), t('Sačuvano, plan je ponovo izračunat.'))) setEditing(null) }} fields={[
            { k: 'leadDays', label: t('Rok isporuke, dana'), type: 'number', nullable: true },
            { k: 'safetyStockL', label: t('Sigurnosna zaliha L'), type: 'number', nullable: true, hint: t('Prazno: dani iz pretpostavki puta prosečna otprema.') },
            { k: 'lotL', label: t('Jedna isporuka L'), type: 'number', nullable: true, hint: t('Predlog količine je umnožak ove.') },
            { k: 'note', label: t('Napomena') },
          ]} />
        </Modal>
      )}
    </>
  )
}
