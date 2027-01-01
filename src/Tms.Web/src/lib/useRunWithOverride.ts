import { useCallback } from 'react'
import { useQueryClient } from '@tanstack/react-query'
import { ApiError, OVERRIDE_REQUIRED } from '../api/client'
import { useAuth } from '../auth/context'
import { t } from '../i18n'
import { notifyError, notifyOk } from './notify'
import { ask } from './prompts'
import { refreshData, useRun } from './useRun'

/**
 * Radnja koju servis može da blokira (npr. rezervoar nije spreman za prijem). Servis tada vraća razlog blokade i oznaku
 * da je premošćenje moguće; korisnik unosi razlog premošćenja i radnja se ponavlja sa njim. Bez razloga se ne ponavlja.
 * Da li korisnik sme da premosti, odlučuje servis. Korisniku bez tog prava razlog se i ne traži, jer bi ga servis odbio:
 * dobija razlog blokade i ko može da je premosti.
 */
export function useRunWithOverride() {
  const run = useRun()
  const queryClient = useQueryClient()
  const { can } = useAuth()
  return useCallback(
    async (action: (overrideReason: string | null) => Promise<unknown>, ok: string, okOverridden: string) => {
      try {
        await action(null)
        notifyOk(ok)
        await refreshData(queryClient)
      } catch (error) {
        if (!(error instanceof ApiError) || !error.details.includes(OVERRIDE_REQUIRED)) return notifyError(error)
        if (!can('override')) return notifyError(new Error(t('{message} Za premošćenje je potrebno posebno pravo (vođa smene).', { message: error.message })))
        const reason = await ask(t('{message}\n\nRazlog premošćenja:', { message: error.message }))
        if (!reason) return
        await run(() => action(reason), okOverridden)
      }
    },
    [run, queryClient, can],
  )
}
