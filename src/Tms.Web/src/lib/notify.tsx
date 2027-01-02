// Kratke poruke u donjem desnom uglu: potvrda traje 4 s, greška 9 s.
import { notifications } from '@mantine/notifications'
import { APPROVAL_PENDING, ApiError, isMachineCode } from '../api/client'

export function notifyOk(message: string) {
  notifications.show({ message, autoClose: 4000, withBorder: true })
}

export function notifyError(error: unknown) {
  const message = error instanceof Error ? error.message : String(error)
  // Oznake za program se ne prikazuju čoveku; ostalo su konkretni razlozi odbijanja.
  const details = error instanceof ApiError ? error.details.filter((d) => !isMachineCode(d)) : []
  notifications.show({
    color: error instanceof ApiError && error.details.includes(APPROVAL_PENDING) ? 'blue' : 'red',
    autoClose: 9000,
    withBorder: true,
    message: (
      <>
        {message}
        {details.length > 0 && (
          <ul className="notice-list">
            {details.map((d) => (
              <li key={d}>{d}</li>
            ))}
          </ul>
        )}
      </>
    ),
  })
}
