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
import { useLookups } from '../../lib/lookups'
import { useRun } from '../../lib/useRun'
import type { PartyView } from './types'

const full = (p: PartyView) => !!(p.data.taxId && p.data.registrationNumber && p.data.street && p.data.city)

/** Podaci firmi koji idu u svaku otpremnicu, jednom uneti. */
export function Parties() {
  const run = useRun()
  const L = useLookups()
  const may = useAuth().can('compliance.manage')
  const list = useQuery({ queryKey: ['delivery-notes', 'parties'], queryFn: () => api<PartyView[]>('GET', '/delivery-notes/parties') })
  const [edit, setEdit] = useState<PartyView | null>(null)
  const [pick, setPick] = useState(false)
  if (!list.data) return <PageState queries={[list]} />
  const rest = L.companies.filter((c) => !list.data.some((p) => p.companyId === c.id))
  return (
    <div className="card">
      <div className="row spread pad">
        <p className="muted">{t('Podaci se unose jednom i idu u svaku otpremnicu. Posle izmene se dopunjavaju i otpremnice koje još nisu poslate.')}</p>
        {may && rest.length > 0 && <ActionButton onClick={() => setPick(true)}>{t('Dodaj firmu')}</ActionButton>}
      </div>
      <DataTable<PartyView>
        rows={list.data}
        rowKey={(p) => p.companyId ?? 0}
        columns={[
          { title: t('Firma'), render: (p) => <>{p.data.name}{p.companyId === null && <span className="sub">{t('podaci terminala')}</span>}</> },
          { title: t('PIB'), render: (p) => p.data.taxId ?? '–' },
          { title: t('Matični broj'), render: (p) => p.data.registrationNumber ?? '–' },
          { title: t('Adresa'), render: (p) => [p.data.street, p.data.city].filter(Boolean).join(', ') || '–' },
          { title: t('Stanje'), render: (p) => (full(p) ? <Pill tone="ok">{t('potpuno')}</Pill> : <Pill tone="warn">{t('nedostaju podaci')}</Pill>) },
          { title: '', render: (p) => may && <ActionButton small primary={!full(p)} onClick={() => setEdit(p)}>{full(p) ? t('Izmeni') : t('Dopuni')}</ActionButton> },
        ]}
      />
      {pick && (
        <Modal opened onClose={() => setPick(false)} size={520} title={t('Dodaj firmu')}>
          <FieldForm
            initial={{}}
            fields={[{ k: 'companyId', label: t('Firma'), type: 'select', required: true, options: () => rest.map((c) => [c.id, c.name ?? '']) }]}
            submitLabel={t('Dalje')}
            onSubmit={(v) => {
              const c = rest.find((x) => x.id === v.companyId)!
              setPick(false)
              setEdit({ id: 0, version: 0, companyId: c.id, used: false, data: { name: c.name ?? '', taxId: null, registrationNumber: null, publicSectorId: null, street: null, city: null, postalCode: null, country: 'RS', phone: null, email: null } })
            }}
          />
        </Modal>
      )}
      {edit && (
        <Modal opened onClose={() => setEdit(null)} size={760} title={edit.data.name}>
          <FieldForm
            initial={edit.data}
            fields={[
              { k: 'name', label: t('Poslovno ime *'), wide: true },
              { k: 'taxId', label: t('PIB *'), hint: t('9 cifara') },
              { k: 'registrationNumber', label: t('Matični broj *'), hint: t('8 cifara') },
              { k: 'street', label: t('Ulica i broj *') },
              { k: 'city', label: t('Mesto *') },
              { k: 'postalCode', label: t('Poštanski broj') },
              { k: 'country', label: t('Zemlja'), hint: t('dva slova, npr. RS') },
              { k: 'publicSectorId', label: t('JBKJS'), hint: t('samo za korisnike javnih sredstava') },
              { k: 'phone', label: t('Telefon') },
              { k: 'email', label: t('E-pošta') },
            ]}
            onSubmit={async (data) => { if (await run(() => api('PUT', '/delivery-notes/parties', { companyId: edit.companyId, version: edit.version, data }), t('Sačuvano.'))) setEdit(null) }}
          />
        </Modal>
      )}
    </div>
  )
}
