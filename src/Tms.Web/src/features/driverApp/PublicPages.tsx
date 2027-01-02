import { DocumentCheckPage } from './DocumentCheckPage'
import { DriverPage } from './DriverPage'

/** Strane koje se otvaraju pre prijave. Za svaku drugu adresu vraća null, pa se prikazuje aplikacija. */
export function publicPage(pathname: string) {
  const page = pathname.replace(/\/+$/, '').split('/').pop()
  return page === 'vozilo' ? <DriverPage /> : page === 'provera' ? <DocumentCheckPage /> : null
}
