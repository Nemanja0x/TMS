// Oblici podataka dolaze iz opisa servisa (Swagger), istog iz kog i ekrani operatera prave svoje tipove:
// kada se API promeni, kiosk se bez usklađivanja ne prevodi. Uvoz je samo tipova, pa u paket kioska ne ulazi ništa.
import type { components } from '../../../Tms.Web/src/api/schema'

type S = components['schemas']

export type KioskInfo = S['Tms.Infrastructure.KioskInfo']
export type KioskCard = S['Tms.Infrastructure.KioskCard']
export type KioskShipment = S['Tms.Application.KioskShipment']
export type KioskSegment = S['Tms.Application.KioskSegment']
export type KioskConfirmation = S['Tms.Application.KioskConfirmation']
