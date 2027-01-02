import { Button } from '@mantine/core'
import { useAuth } from '../../auth/context'
import { t } from '../../i18n'

/** Prijava nalogom firme; prikazuje se samo kada je na servisu podešena. */
export function CompanyButton() {
  const system = useAuth().system as { companySignIn?: string | null } | null
  if (system?.companySignIn == null) return null
  return (
    <Button component="a" href="/signin/company" variant="default">
      {system.companySignIn || t('Prijava nalogom firme')}
    </Button>
  )
}
