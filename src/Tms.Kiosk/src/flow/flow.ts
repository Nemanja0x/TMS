// Tok prijave u radu: drži stanje, prima događaje i izvršava radnje koje mašina zatraži (poziv servisa, listić).
// Ekran se na tok pretplaćuje (App.tsx); testovi ga mogu voziti i bez ekrana.
import { INITIAL, transition, type Event, type State } from './machine'
import { run, type Devices } from './runner'

export interface Flow {
  getState(): State
  dispatch(event: Event): void
  subscribe(listener: () => void): () => void
}

export function createFlow(devices: Devices): Flow {
  let state: State = INITIAL
  const listeners = new Set<() => void>()
  const dispatch = (event: Event) => {
    const [next, effects] = transition(state, event)
    if (next !== state) {
      state = next
      for (const listener of listeners) listener()
    }
    for (const effect of effects) run(effect, devices, dispatch)
  }
  return {
    getState: () => state,
    dispatch,
    subscribe(listener) {
      listeners.add(listener)
      return () => void listeners.delete(listener)
    },
  }
}
