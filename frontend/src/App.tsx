import React from 'react';
import { BrowserRouter, Navigate, Route, Routes } from 'react-router-dom';
import { AppShell } from './components/layout/NavigationSidebar';
import { AuthProvider, useAuth } from './context/AuthContext';
import { UserRealtimeProvider } from './context/UserRealtimeContext';
import ForgotPasswordPage from './pages/ForgotPasswordPage';
import ResetPasswordPage from './pages/ResetPasswordPage';
import LoginPage from './pages/LoginPage';
import RegisterPage from './pages/RegisterPage';
import VerifyEmailPage from './pages/VerifyEmailPage';
import ChatPage from './pages/ChatPage';
import RoomsPage from './pages/RoomsPage';
const CallSmokePage = React.lazy(() => import('./pages/CallSmokePage'));

function AppRoutes() {
  const { user, loading } = useAuth();

  if (loading) {
    return <div className="loading-screen">Loading…</div>;
  }

  if (!user) {
    return (
      <Routes>
        <Route path="/" element={<Navigate to="/login" replace />} />
        <Route path="/login" element={<LoginPage />} />
        <Route path="/register" element={<RegisterPage />} />
        <Route path="/signup" element={<RegisterPage />} />
        <Route path="/forgot-password" element={<ForgotPasswordPage />} />
        <Route path="/reset-password" element={<ResetPasswordPage />} />
        <Route path="/verify-email" element={<VerifyEmailPage />} />
        <Route path="*" element={<Navigate to="/login" replace />} />
      </Routes>
    );
  }

  return (
    <AppShell>
      <Routes>
        <Route path="/" element={<Navigate to="/rooms" replace />} />
        <Route path="/login" element={<Navigate to="/rooms" replace />} />
        <Route path="/register" element={<Navigate to="/rooms" replace />} />
        <Route path="/signup" element={<Navigate to="/rooms" replace />} />
        <Route path="/forgot-password" element={<Navigate to="/rooms" replace />} />
        <Route path="/reset-password" element={<ResetPasswordPage />} />
        <Route path="/verify-email" element={<Navigate to="/rooms" replace />} />
        <Route path="/rooms" element={<RoomsPage />} />
        <Route path="/rooms/:slug" element={<ChatPage />} />
        {process.env.NODE_ENV === 'development' && (
          <Route
            path="/__call-smoke"
            element={
              <React.Suspense fallback={<div className="loading-screen">Loading call smoke harness…</div>}>
                <CallSmokePage />
              </React.Suspense>
            }
          />
        )}
        <Route path="*" element={<Navigate to="/rooms" replace />} />
      </Routes>
    </AppShell>
  );
}

export default function App() {
  return (
    <AuthProvider>
      <BrowserRouter>
        <UserRealtimeProvider>
          <AppRoutes />
        </UserRealtimeProvider>
      </BrowserRouter>
    </AuthProvider>
  );
}
