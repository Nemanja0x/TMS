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
import { dt, fmt, type Tone } from '../../lib/format'
import { nm, useLookups } from '../../lib/lookups'
import { Cancelled, confirmAction } from '../../lib/prompts'
import { useRefreshLookups, useRun } from '../../lib/useRun'
import { APPROVE, askReason, MANAGE, useChoices } from './common'
import type { Conversion, ConversionKind } from './types'

const KIND: Record<ConversionKind, string> = { Downgrade: t('U drugu vrstu robe'), Rework: t('Nazad u preradu') }
const STATUS: Record<Conversion['status'], [string, Tone]> = { Requested: [t('čeka odobrenje'), 'warn'], Booked: [t('proknjiženo'), 'ok'], Rejected: [t('odbijeno'), ''], Reversed: [t('poništeno'), ''] }

export function ConversionsTab() {
  const { can } = useAuth()
  const L = useLookups()
  const run = useRun()
  const refresh = useRefreshLookups()
  const pick = useChoices()
  const [adding, setAdding] = useState(false)
  const list = useQuery({ queryKey: ['blending', 'conversions'], queryFn: () => api<Conversion[]>('GET', '/blending/conversions') })
  const act = (c: Conversion, action: string, ok: string, more: () => Promise<object>) => run(async () => api('POST', `/blending/conversions/${c.id}/${action}`, { version: c.version, ...(await more()) }), ok).then(refresh)
  const reason = async () => ({ reason: await askReason() })
  return (
    <>
      <div className="row"><p className="muted">{t('Roba koja nije za svoj proizvod prelazi u drugu vrstu ili se vraća u preradu. Zahtev ne menja zalihe; knjiži ga tek odobrenje.')}</p>{can(MANAGE) && <ActionButton primary onClick={() => setAdding(true)}>{t('Nov zahtev')}</ActionButton>}</div>
      {!list.data ? <PageState queries={[list]} /> : (
        <div className="card">
          <DataTable rows={list.data} rowKey={(c) => c.id} rowClass={(c) => (c.status === 'Rejected' || c.status === 'Reversed' ? 'dim' : undefined)} columns={[
            { title: t('Broj'), render: (c) => <>{c.number}<span className="sub">{KIND[c.kind]}</span></> },
            { title: t('Stanje'), render: (c) => <><Pill tone={STATUS[c.status][1]}>{STATUS[c.status][0]}</Pill>{c.decidedBy && <span className="sub">{c.decidedBy}, {dt(c.decidedUtc)}</span>}</> },
            { title: t('Odakle'), render: (c) => <>{nm(L.tanks, c.sourceTankId)}<span className="sub">{nm(L.materials, c.sourceMaterialId)}</span></> },
            { title: t('Kuda'), render: (c) => <>{c.targetTankId === c.sourceTankId ? t('isti rezervoar') : nm(L.tanks, c.targetTankId)}<span className="sub">{nm(L.materials, c.targetMaterialId)}</span></> },
            { title: t('Količina, L na 15 °C'), num: true, render: (c) => <>{fmt(c.quantityL15)}<span className="sub">{c.ownerId ? nm(L.companies, c.ownerId) : t('svi vlasnici')}</span></> },
            { title: t('Razlog'), render: (c) => <>{c.reason}<span className="sub">{c.requestedBy}, {dt(c.requestedUtc)}{c.decisionNote && ` · ${c.decisionNote}`}</span></> },
            { title: '', render: (c) => can(APPROVE) && (c.status === 'Requested' ? <div className="row">
              <ActionButton small primary onClick={() => act(c, 'approve', t('Proknjiženo.'), async () => { if (!(await confirmAction(c.sourceTankId === c.targetTankId ? t('Ceo rezervoar menja robu i skida se sa ruku koje su točile staru. Nastaviti?') : t('Proknjižiti promenu? Fizičko prepumpavanje vodi automatika.')))) throw new Cancelled(); return {} })}>{t('Odobri')}</ActionButton>
              <ActionButton small onClick={() => act(c, 'reject', t('Odbijeno.'), reason)}>{t('Odbij')}</ActionButton>
            </div> : c.status === 'Booked' ? <ActionButton small danger onClick={() => act(c, 'reverse', t('Knjiženje je poništeno.'), reason)}>{t('Poništi')}</ActionButton> : null) },
          ]} />
        </div>
      )}
      {adding && (
        <Modal opened onClose={() => setAdding(false)} size={860} title={t('Nov zahtev')}>
          <FieldForm submitLabel={t('Pošalji na odobrenje')} initial={{ kind: 'Downgrade', sampleRequired: true, testId: null }} onSubmit={async (v) => { if (await run(() => api('POST', '/blending/conversions', v), t('Zahtev je napravljen.'))) setAdding(false) }} fields={[
            { k: 'kind', label: t('Šta se radi'), type: 'select', raw: true, required: true, options: () => Object.entries(KIND) },
            { k: 'sourceTankId', label: t('Iz rezervoara *'), type: 'select', options: pick.tanks },
            { k: 'targetTankId', label: t('U rezervoar *'), type: 'select', options: pick.tanks, hint: t('Isti rezervoar: ceo sadržaj menja vrstu na mestu.') },
            { k: 'targetMaterialId', label: t('Kao koja roba *'), type: 'select', options: pick.materials },
            { k: 'ownerId', label: t('Čija roba'), type: 'select', options: pick.owners, hint: t('Prazno samo kada ceo rezervoar menja vrstu.') },
            { k: 'quantityL15', label: t('Količina, L na 15 °C'), type: 'number' },
            { k: 'sampleRequired', label: t('Posle promene se čeka nov uzorak'), type: 'check' },
            { k: 'reason', label: t('Razlog *'), wide: true },
          ]} />
        </Modal>
      )}
    </>
  )
}
