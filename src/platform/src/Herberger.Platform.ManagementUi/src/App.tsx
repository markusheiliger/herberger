import { AppShell } from './AppShell';
import { AppRoutes } from './routes';
import { SessionProvider } from './session';

/** The Management Web UI. The router is supplied by the caller: the browser in production, memory in tests. */
export function App() {
  return (
    <SessionProvider>
      <AppShell>
        <AppRoutes />
      </AppShell>
    </SessionProvider>
  );
}
