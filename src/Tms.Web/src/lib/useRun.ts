import { useCallback } from 'react'
import { useQueryClient, type QueryClient } from '@tanstack/react-query'
import { notifyError, notifyOk } from './notify'
import { Cancelled } from './prompts'

/** Posle izmene se ponovo čita sve što je na ekranu; šifarnici i opis sistema se ne menjaju radnjama nad nalozima. */
export const refreshData = (queryClient: QueryClient) =>
  queryClient.invalidateQueries({ predicate: (query) => query.queryKey[0] !== 'lookups' && query.queryKey[0] !== 'system' })

/**
 * Izvršava radnju, javlja ishod i osvežava podatke na ekranu.
 * Vraća rezultat radnje, ili undefined ako nije uspela (greška je već prikazana) ili je korisnik odustao.
 * `onError` dobija grešku pošto je prikazana, ako ekran na nju treba još nešto da uradi.
 */
export function useRun() {
  const queryClient = useQueryClient()
  return useCallback(
    async <T>(action: () => Promise<T>, ok?: string | ((result: T) => string), onError?: (error: unknown) => void): Promise<T | undefined> => {
      try {
        const result = await action()
        if (ok) notifyOk(typeof ok === 'function' ? ok(result) : ok)
        await refreshData(queryClient)
        return result
      } catch (error) {
        if (error instanceof Cancelled) return undefined
        notifyError(error)
        onError?.(error)
        return undefined
      }
    },
    [queryClient],
  )
}

/**
 * Ponovo čita šifarnike. Poziva se posle izmene zapisa koji su u njima (ostrvo, ruka, rezervoar, kompanija...),
 * jer se šifarnici inače čitaju jednom; bez toga bi sledeća izmena istog zapisa nosila staru verziju.
 */
export function useRefreshLookups() {
  const queryClient = useQueryClient()
  return useCallback(() => queryClient.invalidateQueries({ queryKey: ['lookups'] }), [queryClient])
}
