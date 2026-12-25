import { AppShell } from './AppShell';
import { BackgroundOperations } from './components/BackgroundOperations';
import { NoticeProvider } from './components/Notices';
import { AppRoutes } from './routes';
import { SessionProvider } from './session';

/** The Management Web UI. The router is supplied by the caller: the browser in production, memory in tests. */
export function App() {
  return (
    <SessionProvider>
      <NoticeProvider>
        <AppShell>
          <BackgroundOperations>
            <AppRoutes />
          </BackgroundOperations>
        </AppShell>
      </NoticeProvider>
    </SessionProvider>
  );
}
