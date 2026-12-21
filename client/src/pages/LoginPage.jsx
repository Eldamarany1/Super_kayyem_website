import React, { useState } from 'react';
import { Link, useNavigate, useSearchParams } from 'react-router-dom';
import { useAuth } from '../context/AuthContext';
import '../styles/Auth.css';

function getSafeRedirect(rawRedirect) {
  if (!rawRedirect || typeof rawRedirect !== 'string') return '/';
  const trimmed = rawRedirect.trim();
  if (!trimmed.startsWith('/') || trimmed.startsWith('//') || trimmed.includes('\\')) {
    return '/';
  }
  return trimmed;
}

export function LoginPage() {
  const navigate = useNavigate();
  const [searchParams] = useSearchParams();
  const redirectTarget = getSafeRedirect(searchParams.get('redirect'));
  const signupUrl = searchParams.get('redirect')
    ? `/signup?redirect=${encodeURIComponent(redirectTarget)}`
    : '/signup';
  const { login } = useAuth();
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [loading, setLoading] = useState(false);
  const [errorMessage, setErrorMessage] = useState('');

  const handleSubmit = async (e) => {
    e.preventDefault();
    setLoading(true);
    setErrorMessage('');

    try {
      const res = await fetch('/api/accounts/login', {
        method: 'POST',
        headers: {
          'Content-Type': 'application/json',
        },
        body: JSON.stringify({ email, password }),
      });

      const data = await res.json();

      if (!res.ok) {
        throw new Error(data.error || 'فشل تسجيل الدخول');
      }

      login(data, data.token || data.Token);
      if (document.startViewTransition) {
        document.startViewTransition(() => {
          navigate(redirectTarget, { replace: true });
        });
      } else {
        navigate(redirectTarget, { replace: true });
      }
    } catch (err) {
      setErrorMessage(err.message || 'حدث خطأ في الاتصال بالخادم');
    } finally {
      setLoading(false);
    }
  };

  return (
    <div className="auth-page">
      <div className="auth-card">
        <h1 className="auth-title">تسجيل الدخول</h1>
        <p className="auth-subtitle">مرحباً بعودتك إلى سوبر قيم!</p>
        
        {errorMessage && (
          <div className="alert alert-danger py-2 mb-3 small rounded-3" role="alert">
            {errorMessage}
          </div>
        )}

        <form className="auth-form" onSubmit={handleSubmit}>
          <div className="mb-3">
            <label htmlFor="email" className="form-label">البريد الإلكتروني</label>
            <input
              type="email"
              className="form-control"
              id="email"
              placeholder="name@example.com"
              autoComplete="username webauthn"
              value={email}
              onChange={(e) => setEmail(e.target.value)}
              required
              dir="ltr"
            />
          </div>
          <div className="mb-4">
            <label htmlFor="password" className="form-label">كلمة المرور</label>
            <input
              type="password"
              className="form-control"
              id="password"
              placeholder="••••••••"
              autoComplete="current-password"
              value={password}
              onChange={(e) => setPassword(e.target.value)}
              required
              dir="ltr"
            />
          </div>
          <button
            type="submit"
            className="btn btn-primary w-100"
            disabled={loading}
          >
            {loading ? 'جارٍ تسجيل الدخول...' : 'دخول'}
          </button>
        </form>

        <div className="auth-footer">
          <p>ليس لديك حساب؟ <Link to={signupUrl} viewTransition>أنشئ حساباً جديداً</Link></p>
        </div>
      </div>
    </div>
  );
}

export default LoginPage;
