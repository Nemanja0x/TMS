import { useQuery } from '@tanstack/react-query'
import { api } from '../../api/client'
import { FieldForm } from '../../components/FieldForm'
import { PageState } from '../../components/PageState'
import { languages, t } from '../../i18n'
import { PageHeader } from '../../layout/PageHeader'
import { useTerminal } from '../../lib/terminal'
import type { CountryPack } from '../../api/types'
import { useRun } from '../../lib/useRun'

/** Ono po čemu se jedan terminal razlikuje od drugog: naziv, zona, valuta, jezik dokumenata i pravila za termine. */
export function TerminalPage() {
  const run = useRun()
  const settings = useTerminal()
  const zones = useQuery({ queryKey: ['time-zones'], queryFn: () => api<string[]>('GET', '/terminal/time-zones') })
  const packs = useQuery({ queryKey: ['country-packs'], queryFn: () => api<CountryPack[]>('GET', '/country-packs') })
  return (
    <>
      <PageHeader title={t('Podešavanja terminala')} />
      {settings.data && zones.data && packs.data ? (
        <div className="card">
          <FieldForm
            initial={settings.data}
            fields={[
              { k: 'name', label: t('Naziv terminala') },
              { k: 'address', label: t('Adresa') },
              { k: 'timeZone', label: t('Vremenska zona'), hint: t('Prazno: zona servera.'), type: 'select', raw: true, options: () => zones.data.map((z) => [z, z]) },
              { k: 'currency', label: t('Valuta (npr. EUR)') },
              { k: 'documentLanguage', label: t('Jezik dokumenata'), type: 'select', raw: true, required: true, options: () => languages.map((l) => [l.value, l.label]) },
              { k: 'appointmentRequired', label: t('Vozilo mora da ima zakazan termin'), type: 'check' },
              { k: 'earlyMinutes', label: t('Koliko minuta ranije sme da se prijavi'), type: 'number' },
              { k: 'lateMinutes', label: t('Koliko minuta posle kraja termina sme da se prijavi'), type: 'number' },
              { k: 'countryPack', label: t('Paket zemlje'), hint: t('Kako izgleda oznaka akciznog dokumenta i u kojoj jedinici se prijavljuje.'), type: 'select', raw: true, required: true, options: () => packs.data.map((p) => [p.code, p.name]) },
              { k: 'exciseNumber', label: t('Akcizni broj terminala') },
              { k: 'truckCheckRequired', label: t('Pretakanje počinje tek posle pregleda cisterne'), type: 'check' },
            ]}
            onSubmit={async (values) => void (await run(() => api('PUT', '/terminal', values), t('Sačuvano.')))}
          />
        </div>
      ) : (
        <PageState queries={[settings, zones, packs]} />
      )}
    </>
  )
}
