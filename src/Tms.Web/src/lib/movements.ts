// Nazivi promena stanja robe, isti na ekranima terminala i na portalu.
import type { StockMovementKind } from '../api/types'
import { t } from '../i18n'

export const MOVEMENT: Record<StockMovementKind, string> = {
  Opening: t('Početno stanje'),
  Receipt: t('Prijem'),
  Return: t('Povraćaj'),
  Dispatch: t('Otprema'),
  TransferIn: t('Transfer u rezervoar'),
  TransferOut: t('Transfer iz rezervoara'),
  OwnershipIn: t('Preuzeto vlasništvo'),
  OwnershipOut: t('Predato vlasništvo'),
  Gain: t('Dobitak'),
  Loss: t('Gubitak'),
  Closing: t('Zatvaranje sublot-a'),
}
