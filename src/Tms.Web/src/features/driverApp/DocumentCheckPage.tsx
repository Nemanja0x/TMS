// Javna provera dokumenta iz QR koda. Pokazuje samo stanje zapisa: bez broja, robe, vozila i imena.
import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Loader } from '@mantine/core'
import { Pill } from '../../components/Pill'
import { t } from '../../i18n'
import type { Tone } from '../../lib/format'
import { checkDocument } from './driverApi'
import { PublicFrame } from './parts'

const STATE: Record<'Valid' | 'Changed' | 'Withdrawn' | 'Unknown', [string, Tone]> = {
  Valid: [t('Dokument je izdat i nije menjan.'), 'ok'],
  Changed: [t('Dokument je izdat, ali je zapis posle toga promenjen.'), 'bad'],
  Withdrawn: [t('Dokument je povučen ili zamenjen novim.'), 'bad'],
  Unknown: [t('Ovaj kod ne pripada nijednom izdatom dokumentu.'), 'bad'],
}

export function DocumentCheckPage() {
  const [code] = useState(() => window.location.hash.slice(1))
  const check = useQuery({ queryKey: ['document-check', code], queryFn: () => checkDocument(code) })
  const state = check.data && STATE[check.data.state]
  return (
    <PublicFrame title={t('Provera dokumenta')}>
      <div className="card">
        {check.error ? <p role="alert">{check.error.message}</p> : state ? <p role="status"><Pill tone={state[1]}>{state[0]}</Pill></p> : <Loader size="sm" />}
        <p>{t('Proverava se zapis kod izdavaoca, a ne papir koji držite. Kod može da bude prepisan na drugi papir, pa sadržaj uporedite sa izdavaocem.')}</p>
        <p className="muted">{t('Ovo nije kvalifikovani elektronski potpis ni pečat.')}</p>
      </div>
    </PublicFrame>
  )
}
