import { Loader } from '@mantine/core'
import { Navigate, Route, Routes } from 'react-router'
import { useAuth } from './auth/context'
import { ForcedPasswordPage } from './auth/ForcedPasswordPage'
import { LoginPage } from './auth/LoginPage'
import { Shell } from './layout/Shell'
import { OverviewPage } from './pages/overview/OverviewPage'
import { QueuePage } from './pages/queue/QueuePage'
import { ShipmentDetailRoute } from './pages/shipments/ShipmentDetail'
import { ShipmentsPage } from './pages/shipments/ShipmentsPage'
import { StockPage } from './pages/stock/StockPage'

export function App() {
  const { state } = useAuth()
  switch (state.status) {
    case 'loading':
      return (
        <div className="center">
          <Loader />
        </div>
      )
    case 'unavailable':
      return (
        <div className="center">
          <div className="card">Servis nije dostupan: {state.error}</div>
        </div>
      )
    case 'anonymous':
      return <LoginPage />
    case 'mustChangePassword':
      return <ForcedPasswordPage me={state.me} />
    case 'ready':
      return (
        <Routes>
          <Route element={<Shell />}>
            <Route index element={<Navigate to="/pregled" replace />} />
            <Route path="pregled" element={<OverviewPage />} />
            <Route path="red" element={<QueuePage />} />
            <Route path="zalihe" element={<StockPage />} />
            <Route path="nalozi" element={<ShipmentsPage />}>
              <Route path=":id" element={<ShipmentDetailRoute />} />
            </Route>
            <Route path="*" element={<Navigate to="/pregled" replace />} />
          </Route>
        </Routes>
      )
  }
}
