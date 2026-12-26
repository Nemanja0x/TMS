// Kiosk za vozače: prijava vozila karticom, pregled naloga i komora, potvrda PIN-om, redni broj.
// Ovde se sastavljaju delovi: servis, čitač kartica, štampač listića, tok prijave i ekrani.
import { useCallback, useEffect, useMemo, useState, useSyncExternalStore } from 'react'
import { ApiFailure, createApi, type KioskApi } from './api/client'
import { readDeviceKey, saveDeviceKey } from './api/deviceKey'
import type { KioskInfo } from './api/types'
import { isSimulated, keyboardReader, simulatedReader, type CardReader } from './devices/cardReader'
import { noPrinter, type TicketPrinter } from './devices/ticketPrinter'
import { PLAN, stepsFor } from './flow/plan'
import { createFlow } from './flow/flow'
import { DEFAULT_LANGUAGE, TextsProvider, textsFor } from './i18n'
import { BusyScreen, DoneScreen, IdleScreen, MessageScreen, type FrameInfo } from './screens/Screens'
import { SetupScreen, type ConnectResult } from './screens/Setup'
import { STEP_SCREENS } from './screens/registry'
import type { ProgressStep } from './ui/Frame'
import { applyTheme, readTheme, type Theme } from './ui/theme'
import { IdleGuard } from './ui/timing'

/** Podaci kioska dok se servis još nije javio: bez simulacije i bez spiska kartica. */
const NO_INFO: KioskInfo = { terminal: '', simulation: false, cardReader: 'Keyboard', idleSeconds: 60, resultSeconds: 20, demoCards: [] }
const SETUP_HASH = '#podesavanje'

export interface AppProps {
  /** Zamene za testove; u radu se sve pravi ovde. */
  api?: KioskApi
  reader?: CardReader
  printer?: TicketPrinter
  /** Na koliko se proverava da li se servis javlja dok kiosk čeka karticu. */
  heartbeatMs?: number
}

function useHash() {
  const [hash, setHash] = useState(() => window.location.hash)
  useEffect(() => {
    const onChange = () => setHash(window.location.hash)
    window.addEventListener('hashchange', onChange)
    return () => window.removeEventListener('hashchange', onChange)
  }, [])
  return hash
}

export function App({ api: givenApi, reader: givenReader, printer = noPrinter, heartbeatMs = 20_000 }: AppProps) {
  const texts = useMemo(() => textsFor(DEFAULT_LANGUAGE), [])
  const [hasKey, setHasKey] = useState(() => readDeviceKey() !== null)
  const api = useMemo(() => givenApi ?? createApi(readDeviceKey), [givenApi])
  const flow = useMemo(() => createFlow({ api, printer }), [api, printer])
  const state = useSyncExternalStore(flow.subscribe, flow.getState)
  const dispatch = flow.dispatch
  const [info, setInfo] = useState<KioskInfo | null>(null)
  const [online, setOnline] = useState(true)
  const [theme, setTheme] = useState<Theme>(readTheme)
  const hash = useHash()

  useEffect(() => applyTheme(theme), [theme])

  /** Pita servis za podatke kioska; usput se vidi da li se servis javlja i da li poznaje ovaj kiosk. */
  const refresh = useCallback(async (): Promise<ConnectResult> => {
    try {
      setInfo(await api.info())
      setOnline(true)
      dispatch({ type: 'connected' })
      return 'ok'
    } catch (error) {
      if (error instanceof ApiFailure && error.kind === 'notConnected') {
        dispatch({ type: 'disconnected' })
        return 'refused'
      }
      setOnline(false)
      return 'unavailable'
    }
  }, [api, dispatch])

  useEffect(() => {
    const first = window.setTimeout(() => void refresh(), 0)
    // Dok vozač prolazi prijavu, servis se ionako zove; provera ide samo dok kiosk čeka.
    const timer = window.setInterval(() => {
      const at = flow.getState().at
      if (at === 'idle' || at === 'notConnected') void refresh()
    }, heartbeatMs)
    return () => {
      window.clearTimeout(first)
      window.clearInterval(timer)
    }
  }, [refresh, flow, heartbeatMs])

  const setupOpen = state.at === 'notConnected' || hash === SETUP_HASH
  const current = info ?? NO_INFO
  const reader = useMemo(() => givenReader ?? (current.cardReader === 'Simulation' ? simulatedReader() : keyboardReader()), [givenReader, current.cardReader])
  useEffect(() => {
    // Dok je podešavanje otvoreno serviser kuca ključ, pa se tastatura ne tumači kao čitač.
    if (setupOpen) return
    return reader.listen((tag) => dispatch({ type: 'card', tag }))
  }, [reader, setupOpen, dispatch])

  const reset = useCallback(() => dispatch({ type: 'reset' }), [dispatch])

  const connect = useCallback(
    async (key: string): Promise<ConnectResult> => {
      // Ključ se proverava pozivom servisa; ako ga servis ne prihvati, vraća se onaj koji je bio.
      const previous = readDeviceKey()
      saveDeviceKey(key)
      const result = await refresh()
      if (result === 'ok') setHasKey(true)
      else {
        saveDeviceKey(previous)
        // Odbijen ključ ne sme da ostavi kiosk nepovezanim ako je prethodna veza i dalje ispravna.
        void refresh()
      }
      return result
    },
    [refresh],
  )
  const forget = useCallback(() => {
    saveDeviceKey(null)
    setHasKey(false)
    void refresh()
  }, [refresh])
  const closeSetup = useCallback(() => {
    window.history.replaceState(null, '', window.location.pathname + window.location.search)
    window.dispatchEvent(new HashChangeEvent('hashchange'))
  }, [])

  // PIN se u koracima prikazuje samo vozaču koji ga ima; pre očitane kartice se to ne zna, pa je korak tu.
  const pinApplies = state.at === 'step' || state.at === 'confirming' ? state.session.shipment?.pinRequired !== false : state.at === 'done' ? state.shipment.pinRequired : true
  const steps: ProgressStep[] = pinApplies ? ['card', 'order', 'pin', 'number'] : ['card', 'order', 'number']
  const frame: FrameInfo = { terminal: current.terminal, simulation: current.simulation, steps }

  let screen
  if (setupOpen) {
    const connected = state.at !== 'notConnected'
    screen = (
      <SetupScreen
        connection={!connected ? 'none' : hasKey ? 'key' : 'login'}
        theme={theme}
        onTheme={setTheme}
        onConnect={connect}
        onForget={forget}
        onClose={connected ? closeSetup : undefined}
      />
    )
  } else if (state.at === 'idle') {
    screen = <IdleScreen frame={frame} online={online} demoCards={isSimulated(reader) ? current.demoCards : null} onPresent={(tag) => isSimulated(reader) && reader.present(tag)} />
  } else if (state.at === 'reading') {
    screen = <BusyScreen frame={frame} progress="card" title="reading.title" />
  } else if (state.at === 'confirming') {
    screen = <BusyScreen frame={frame} progress={pinApplies ? 'pin' : 'order'} title="confirming.title" />
  } else if (state.at === 'done') {
    screen = <DoneScreen key={state.seq} frame={frame} shipment={state.shipment} confirmation={state.confirmation} seconds={current.resultSeconds} onFinish={reset} />
  } else if (state.at === 'message') {
    screen = <MessageScreen key={state.seq} frame={frame} message={state.message} seconds={current.resultSeconds} onFinish={reset} />
  } else if (state.at === 'step') {
    const Step = STEP_SCREENS[state.step]
    const applicable = stepsFor(PLAN, state.session)
    screen = (
      <>
        <Step
          key={`${state.seq}-${state.step}`}
          session={state.session}
          note={state.note}
          canGoBack={applicable.findIndex((s) => s.id === state.step) > 0}
          answer={(value) => dispatch({ type: 'answer', value })}
          back={() => dispatch({ type: 'back' })}
          cancel={reset}
          frame={frame}
          keyboard={isSimulated(reader)}
        />
        <IdleGuard key={`guard-${state.seq}-${state.step}`} seconds={current.idleSeconds} onTimeout={reset} />
      </>
    )
  }
  return <TextsProvider value={texts}>{screen}</TextsProvider>
}
