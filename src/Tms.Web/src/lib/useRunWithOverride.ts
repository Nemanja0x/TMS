import { useCallback } from 'react'
import { useQueryClient } from '@tanstack/react-query'
import { ApiError, OVERRIDE_REQUIRED } from '../api/client'
import { notifyError, notifyOk } from './notify'
import { ask } from './prompts'
import { refreshData, useRun } from './useRun'

/**
 * Radnja koju servis može da blokira (npr. rezervoar nije spreman za prijem). Servis tada vraća razlog blokade i oznaku
 * da je premošćenje moguće; korisnik unosi razlog premošćenja i radnja se ponavlja sa njim. Bez razloga se ne ponavlja.
 * Da li korisnik sme da premosti, odlučuje servis.
 */
export function useRunWithOverride() {
  const run = useRun()
  const queryClient = useQueryClient()
  return useCallback(
    async (action: (overrideReason: string | null) => Promise<unknown>, ok: string, okOverridden: string) => {
      try {
        await action(null)
        notifyOk(ok)
        await refreshData(queryClient)
      } catch (error) {
        if (!(error instanceof ApiError) || !error.details.includes(OVERRIDE_REQUIRED)) return notifyError(error)
        const reason = await ask(error.message + '\n\nRazlog premošćenja:')
        if (!reason) return
        await run(() => action(reason), okOverridden)
      }
    },
    [run, queryClient],
  )
}
