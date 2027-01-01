import './language'
import '@testing-library/jest-dom/vitest'
import { afterEach, vi } from 'vitest'
import { cleanup } from '@testing-library/react'
import { notifications } from '@mantine/notifications'
import { settle, snapshot } from '../lib/prompts'

// jsdom nema ove delove pregledača, a Mantine ih koristi.
Object.defineProperty(window, 'matchMedia', {
  writable: true,
  value: (query: string) => ({ matches: false, media: query, onchange: null, addEventListener: vi.fn(), removeEventListener: vi.fn(), addListener: vi.fn(), removeListener: vi.fn(), dispatchEvent: vi.fn() }),
})
class ResizeObserverStub {
  observe() {}
  unobserve() {}
  disconnect() {}
}
window.ResizeObserver = ResizeObserverStub
window.HTMLElement.prototype.scrollIntoView = () => {}

afterEach(() => {
  cleanup()
  vi.restoreAllMocks()
  // Pitanje koje je test ostavio otvoreno i poruke koje još nisu nestale ne smeju da pređu u sledeći test.
  snapshot().forEach(settle)
  notifications.clean()
  notifications.cleanQueue()
})
