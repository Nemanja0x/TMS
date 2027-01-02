import { useCallback } from 'react'
import { useRefreshLookups, useRun } from '../../lib/useRun'

/** Kao `useRun`, za radnje koje opremu zatvaraju ili vraćaju: posle njih šifarnik ruku, ostrva i rezervoara više ne važi. */
export function useRunClosing(): ReturnType<typeof useRun> {
  const run = useRun()
  const refresh = useRefreshLookups()
  return useCallback(async (action, ok, onError) => { const result = await run(action, ok, onError); void refresh(); return result }, [run, refresh])
}
