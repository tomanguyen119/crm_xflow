import { Route, Routes } from 'react-router-dom';
import LoginPage from '@/pages/auth/LoginPage';
import { NotFoundPage } from '@/pages/auth/StatusPages';
import { AppLayout } from '@/components/layout/AppLayout';
import { RequireAuth } from './guards';

export function App() {
  return (
    <Routes>
      <Route path="/login" element={<LoginPage />} />
      <Route element={<RequireAuth><AppLayout /></RequireAuth>}>
        <Route path="*" element={<NotFoundPage />} />
      </Route>
    </Routes>
  );
}
