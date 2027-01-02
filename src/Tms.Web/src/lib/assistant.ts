// Zajedničko za ekrane pomoćnika: nazivi, čekanje odgovora i radnje nad predlozima.
import { useQuery } from '@tanstack/react-query'
import { api } from '../api/client'
import type { AiKind, AiProposal, AiState, AiTask, AttentionItem } from '../api/types'
import { useAuth } from '../auth/context'
import { t } from '../i18n'
import type { Tone } from './format'

export const ASSISTANT = 'assistant.use'
export const PROPOSAL: Record<AiProposal['kind'] | 'SetupImport', string> = {
  Order: t('Porudžbina'),
  LateEntry: t('Naknadni unos utovara'),
  QualityTest: t('Ispitivanje robe'),
  Credential: t('Dozvola ili obuka'),
  Note: t('Zapis u dnevnik'),
  BlockUnit: t('Blokada vozila'),
  QueueOrder: t('Redosled poziva'),
  LossReview: t('Pregled razlike'),
  DevicePoints: t('Opis signala uređaja'),
  SetupImport: t('Podešavanje iz spiska'),
}
export const DECISION: Record<AiProposal['status'], [string, Tone]> = { Open: [t('čeka odluku'), 'warn'], Accepted: [t('prihvaćen'), 'ok'], Rejected: [t('odbijen'), 'bad'], Expired: [t('istekao'), ''] }
export const READING: [AiKind, string][] = [
  ['Order', t('Porudžbina')],
  ['PaperTicket', t('Papirni listić o utovaru')],
  ['Certificate', t('Izveštaj laboratorije')],
  ['Credential', t('Dozvola ili obuka')],
  ['Event', t('Šta se desilo')],
]
export const ATTENTION: Record<AttentionItem['level'], [string, Tone]> = { Now: [t('odmah'), 'bad'], Today: [t('danas'), 'warn'], Soon: [t('uskoro'), 'info'] }

const finished = (task?: AiTask) => task?.status === 'Done' || task?.status === 'Failed'
/** Odgovor sprema servis u pozadini; ekran pita dok ne bude gotov. */
export const useTask = (id: number | null) =>
  useQuery({ queryKey: ['assistant', 'task', id], queryFn: () => api<AiTask>('GET', `/assistant/tasks/${id}`), enabled: id !== null, refetchInterval: (query) => (finished(query.state.data) ? false : 1000) })
export const useAssistantState = () => {
  const { can } = useAuth()
  return useQuery({ queryKey: ['assistant', 'state'], queryFn: () => api<AiState>('GET', '/assistant/state'), enabled: can(ASSISTANT) })
}
export const useAttention = () => useQuery({ queryKey: ['attention'], queryFn: () => api<AttentionItem[]>('GET', '/attention'), refetchInterval: 30000 })
