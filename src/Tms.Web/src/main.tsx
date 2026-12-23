import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import { MantineProvider } from '@mantine/core'
import { Notifications } from '@mantine/notifications'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { BrowserRouter } from 'react-router'
import '@mantine/core/styles.css'
import '@mantine/notifications/styles.css'
import './app.css'
import { App } from './App'
import { AuthProvider } from './auth/AuthProvider'
import { fromLegacyAddress } from './lib/legacyAddress'
import { PromptHost } from './lib/PromptHost'
import { theme } from './theme'

// Sačuvana adresa ranijih ekrana (/#nalozi) se pre prikaza zamenjuje novom.
const moved = fromLegacyAddress(window.location.pathname, window.location.hash)
if (moved) window.history.replaceState(null, '', moved)

// Podaci se čitaju kad ekran to traži i posle svake izmene; nema tihog ponavljanja neuspelih zahteva.
const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false, refetchOnWindowFocus: false } } })

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <MantineProvider theme={theme} defaultColorScheme="light">
      <Notifications position="bottom-right" />
      <QueryClientProvider client={queryClient}>
        <BrowserRouter basename={import.meta.env.BASE_URL.replace(/\/$/, '')}>
          <AuthProvider>
            <App />
            <PromptHost />
          </AuthProvider>
        </BrowserRouter>
      </QueryClientProvider>
    </MantineProvider>
  </StrictMode>,
)
