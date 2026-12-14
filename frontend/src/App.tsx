import React from 'react';
import { BrowserRouter, Navigate, Outlet, Route, Routes, useLocation } from 'react-router-dom';
import { AppShell } from './components/layout/NavigationSidebar';
import { SplashScreen } from './components/ui/SplashScreen';
import { AuthProvider, useAuth } from './context/AuthContext';
import { ThemeProvider } from './theme/ThemeContext';
import { UserRealtimeProvider } from './context/UserRealtimeContext';
import CompleteSignupPage from './pages/CompleteSignupPage';
import ForgotPasswordPage from './pages/ForgotPasswordPage';
import LoginPage from './pages/LoginPage';
import ResetPasswordPage from './pages/ResetPasswordPage';
import SignupPage from './pages/SignupPage';
import ChatPage from './pages/ChatPage';
import RoomsPage from './pages/RoomsPage';

const CallSmokePage = React.lazy(() => import('./pages/CallSmokePage'));

function RedirectToLogin() {
  const location = useLocation();
  return <Navigate to="/login" replace state={{ from: location }} />;
}

function AppRoutes() {
  const { user, loading } = useAuth();

  if (loading) {
    return <SplashScreen />;
  }

  return (
    <Routes>
      <Route path="/complete-signup" element={<CompleteSignupPage />} />
      <Route path="/signup/complete" element={<CompleteSignupPage />} />
      <Route path="/reset-password" element={<ResetPasswordPage />} />

      {!user ? (
        <>
          <Route path="/" element={<RedirectToLogin />} />
          <Route path="/login" element={<LoginPage />} />
          <Route path="/signup" element={<SignupPage />} />
          <Route path="/register" element={<Navigate to="/signup" replace />} />
          <Route path="/forgot-password" element={<ForgotPasswordPage />} />
          <Route path="/verify-email" element={<Navigate to="/login" replace />} />
          <Route path="*" element={<RedirectToLogin />} />
        </>
      ) : (
        <Route
          element={
            <AppShell>
              <Outlet />
            </AppShell>
          }
        >
          <Route path="/" element={<Navigate to="/rooms" replace />} />
          <Route path="/login" element={<Navigate to="/rooms" replace />} />
          <Route path="/signup" element={<Navigate to="/rooms" replace />} />
          <Route path="/register" element={<Navigate to="/rooms" replace />} />
          <Route path="/forgot-password" element={<Navigate to="/rooms" replace />} />
          <Route path="/verify-email" element={<Navigate to="/rooms" replace />} />
          <Route path="/rooms" element={<RoomsPage />} />
          <Route path="/rooms/:slug" element={<ChatPage />} />
          {process.env.NODE_ENV === 'development' ? (
            <Route
              path="/__call-smoke"
              element={
                <React.Suspense
                  fallback={<div className="loading-screen">Loading call smoke harness…</div>}
                >
                  <CallSmokePage />
                </React.Suspense>
              }
            />
          ) : null}
          <Route path="*" element={<Navigate to="/rooms" replace />} />
        </Route>
      )}
    </Routes>
  );
}

export default function App() {
  return (
    <ThemeProvider>
      <AuthProvider>
        <BrowserRouter>
          <UserRealtimeProvider>
            <AppRoutes />
          </UserRealtimeProvider>
        </BrowserRouter>
      </AuthProvider>
    </ThemeProvider>
  );
}
