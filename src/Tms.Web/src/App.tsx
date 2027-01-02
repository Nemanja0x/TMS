import { Loader } from '@mantine/core'
import { Navigate, Route, Routes } from 'react-router'
import { useAuth } from './auth/context'
import { ForcedPasswordPage } from './auth/ForcedPasswordPage'
import { LoginPage } from './auth/LoginPage'
import { Shell } from './layout/Shell'
import { DriverFlowPage } from './pages/driver/DriverFlowPage'
import { LogPage } from './pages/log/LogPage'
import { MasterDataPage, OrdersPage } from './pages/master/EntityView'
import { PipelinePage } from './pages/pipeline/PipelinePage'
import { RailBoardPage } from './pages/rail/RailBoardPage'
import { MonitorPage } from './pages/monitor/MonitorPage'
import { OverviewPage } from './pages/overview/OverviewPage'
import { QueuePage } from './pages/queue/QueuePage'
import { ShipmentDetailRoute } from './pages/shipments/ShipmentDetail'
import { ShipmentsPage } from './pages/shipments/ShipmentsPage'
import { SimulatorPage } from './pages/simulator/SimulatorPage'
import { StockPage } from './pages/stock/StockPage'
import { UsersPage } from './pages/users/UsersPage'
import { AppointmentsPage } from './pages/appointments/AppointmentsPage'
import { HistoryPage } from './pages/history/HistoryPage'
import { LiftingPage } from './pages/lifting/LiftingPage'
import { QualityPage } from './pages/quality/QualityPage'
import { ReportsPage } from './pages/reports/ReportsPage'
import { TerminalPage } from './pages/terminal/TerminalPage'
import { BillingPage } from './pages/billing/BillingPage'
import { OwnersPage } from './pages/owners/OwnersPage'
import { RequestsPage } from './pages/requests/RequestsPage'
import { BalancePage } from './pages/balance/BalancePage'
import { BioPage } from './pages/compliance/BioPage'
import { CredentialsPage } from './pages/compliance/CredentialsPage'
import { ExcisePage } from './pages/compliance/ExcisePage'
import { AssistantPage } from './pages/assistant/AssistantPage'
import { ContinuityPage } from './pages/continuity/ContinuityPage'
import { MarinePage } from './pages/marine/MarinePage'
import { DevicesPage } from './pages/devices/DevicesPage'
import { MetersPage } from './pages/meters/MetersPage'
import { NotificationsPage } from './pages/notifications/NotificationsPage'
import { ImportPage } from './pages/import/ImportPage'
import { features } from './features'
import { SecondFactorPage } from './features/sites/SecondFactor'
import { PortalApp } from './portal/PortalApp'
import { t } from './i18n'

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
          <div className="card">{t('Servis nije dostupan: {error}', { error: state.error })}</div>
        </div>
      )
    case 'anonymous':
      return <LoginPage />
    case 'mustChangePassword':
      return <ForcedPasswordPage me={state.me} />
    case 'secondFactor':
      return <SecondFactorPage key={state.needs} needs={state.needs} />
    case 'ready':
      // Korisnik kupca ili prevoznika ima svoju aplikaciju; ekrani terminala mu se i ne učitavaju.
      if (state.me.companyId) return <PortalApp />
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
            <Route path="vlasnici" element={<OwnersPage />} />
            <Route path="zahtevi" element={<RequestsPage />} />
            {can('billing.manage') && <Route path="obracun" element={<BillingPage />} />}
            <Route path="bilans" element={<BalancePage />} />
            <Route path="uredjaji" element={<DevicesPage />} />
            <Route path="merila" element={<MetersPage />} />
            <Route path="pristan" element={<MarinePage />} />
            <Route path="cevovod" element={<PipelinePage />} />
            <Route path="vagoni" element={<RailBoardPage />} />
            <Route path="pomocnik" element={<AssistantPage />} />
            <Route path="neprekidnost" element={<ContinuityPage />} />
            <Route path="dozvole" element={<CredentialsPage />} />
            <Route path="akciza" element={<ExcisePage />} />
            <Route path="biogorivo" element={<BioPage />} />
            <Route path="obavestenja" element={<NotificationsPage />} />
            <Route path="uvoz" element={<ImportPage />} />
            <Route path="kvalitet" element={<QualityPage />} />
            <Route path="kvote" element={<LiftingPage />} />
            <Route path="termini" element={<AppointmentsPage />} />
            <Route path="izvestaji" element={<ReportsPage />} />
            <Route path="istorija" element={<HistoryPage />} />
            {can('master.edit') && <Route path="terminal" element={<TerminalPage />} />}
            {can('users.manage') && <Route path="korisnici" element={<UsersPage />} />}
            <Route path="nalozi" element={<ShipmentsPage />}>
              <Route path=":id" element={<ShipmentDetailRoute />} />
            </Route>
            {features.flatMap((f) => f.routes).filter((r) => !r.permission || can(r.permission)).map((r) => (
              <Route key={r.path} path={r.path} element={r.element} />
            ))}
            <Route path="*" element={<Navigate to="/pregled" replace />} />
          </Route>
        </Routes>
      )
  }
}
