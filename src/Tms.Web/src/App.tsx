import { Loader } from '@mantine/core'
import { Navigate, Route, Routes } from 'react-router'
import { useAuth } from './auth/context'
import { ForcedPasswordPage } from './auth/ForcedPasswordPage'
import { LoginPage } from './auth/LoginPage'
import { Shell } from './layout/Shell'
import { DriverFlowPage } from './pages/driver/DriverFlowPage'
import { LogPage } from './pages/log/LogPage'
import { MasterDataPage, OrdersPage } from './pages/master/EntityView'
import { MonitorPage } from './pages/monitor/MonitorPage'
import { OverviewPage } from './pages/overview/OverviewPage'
import { QueuePage } from './pages/queue/QueuePage'
import { ShipmentDetailRoute } from './pages/shipments/ShipmentDetail'
import { ShipmentsPage } from './pages/shipments/ShipmentsPage'
import { SimulatorPage } from './pages/simulator/SimulatorPage'
import { StockPage } from './pages/stock/StockPage'
import { UsersPage } from './pages/users/UsersPage'

export function App() {
  const { state, can } = useAuth()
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
            <Route path="porudzbine" element={<OrdersPage />} />
            <Route path="maticni" element={<MasterDataPage />} />
            <Route path="vozac" element={<DriverFlowPage />} />
            <Route path="monitor" element={<MonitorPage />} />
            <Route path="simulator" element={<SimulatorPage />} />
            <Route path="dnevnik" element={<LogPage />} />
            {can('users.manage') && <Route path="korisnici" element={<UsersPage />} />}
            <Route path="nalozi" element={<ShipmentsPage />}>
              <Route path=":id" element={<ShipmentDetailRoute />} />
            </Route>
            <Route path="*" element={<Navigate to="/pregled" replace />} />
          </Route>
        </Routes>
      )
  }
}
