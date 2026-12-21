import { createContext, useContext, useState, useEffect, useCallback } from 'react';

const AuthContext = createContext(null);

const STORAGE_KEY = 'super_kayyem_user';
const TOKEN_STORAGE_KEY = 'super_kayyem_token';

function sanitizeUserProfile(userData) {
  if (!userData) return null;
  const { password, Password, token, Token, ...safeProfile } = userData;
  return safeProfile;
}

export function AuthProvider({ children }) {
  const [user, setUser] = useState(() => {
    try {
      const saved = localStorage.getItem(STORAGE_KEY);
      return saved ? sanitizeUserProfile(JSON.parse(saved)) : null;
    } catch {
      return null;
    }
  });

  const [token, setToken] = useState(() => {
    try {
      return sessionStorage.getItem(TOKEN_STORAGE_KEY) || null;
    } catch {
      return null;
    }
  });

  // Save to localStorage whenever user state changes
  useEffect(() => {
    if (user) {
      localStorage.setItem(STORAGE_KEY, JSON.stringify(sanitizeUserProfile(user)));
    } else {
      localStorage.removeItem(STORAGE_KEY);
    }
  }, [user]);

  useEffect(() => {
    if (token) {
      sessionStorage.setItem(TOKEN_STORAGE_KEY, token);
    } else {
      sessionStorage.removeItem(TOKEN_STORAGE_KEY);
    }
  }, [token]);

  const logout = useCallback(() => {
    setUser(null);
    setToken(null);
    localStorage.removeItem(STORAGE_KEY);
    sessionStorage.removeItem(TOKEN_STORAGE_KEY);
  }, []);

  // Two-way synchronization: fetch latest account data from MongoDB in background
  const refreshUser = useCallback(async () => {
    if (!user?.id || !token) return;
    try {
      const res = await fetch(`/api/accounts/${user.id}`, {
        headers: {
          Authorization: `Bearer ${token}`,
        },
      });
      if (res.status === 401) {
        logout();
        return;
      }
      if (res.ok) {
        const freshUser = sanitizeUserProfile(await res.json());
        setUser(freshUser);
        localStorage.setItem(STORAGE_KEY, JSON.stringify(freshUser));
      }
    } catch (err) {
      console.warn('Could not refresh user session from server:', err);
    }
  }, [user?.id, token, logout]);

  // Run refresh on initial load if user is logged in
  useEffect(() => {
    if (user?.id && token) {
      refreshUser();
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const login = useCallback((userData, explicitToken = null) => {
    const jwt = explicitToken || userData?.token || userData?.Token || null;
    const safeProfile = sanitizeUserProfile(userData);
    setUser(safeProfile);
    localStorage.setItem(STORAGE_KEY, JSON.stringify(safeProfile));
    if (jwt) {
      setToken(jwt);
      sessionStorage.setItem(TOKEN_STORAGE_KEY, jwt);
    }
  }, []);

  const updateUser = useCallback((updatedData) => {
    setUser((prev) => {
      const merged = sanitizeUserProfile({ ...prev, ...updatedData });
      localStorage.setItem(STORAGE_KEY, JSON.stringify(merged));
      return merged;
    });
  }, []);

  // Check if current user owns a story
  const ownsStory = useCallback(
    (storyId) => {
      if (!user) return false;
      const ids = user.ownedStoryIds || user.OwnedStoryIds || [];
      return ids.includes(Number(storyId));
    },
    [user]
  );

  // Add story to owned list ("Add to My Library")
  const ownStory = useCallback(
    async (storyId) => {
      if (!user?.id || !token) return { success: false, error: 'يجب تسجيل الدخول أولاً' };
      try {
        const res = await fetch(`/api/accounts/${user.id}/own-story/${storyId}`, {
          method: 'POST',
          headers: {
            Authorization: `Bearer ${token}`,
          },
        });
        if (!res.ok) {
          const err = await res.json();
          throw new Error(err.error || 'فشل إضافة القصة');
        }
        const data = await res.json();
        updateUser({ ownedStoryIds: data.ownedStoryIds });
        return { success: true, ownedStoryIds: data.ownedStoryIds };
      } catch (err) {
        return { success: false, error: err.message };
      }
    },
    [user?.id, token, updateUser]
  );

  const value = {
    user,
    token,
    isAuthenticated: Boolean(user && token),
    login,
    logout,
    updateUser,
    refreshUser,
    ownsStory,
    ownStory,
  };

  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>;
}

export function useAuth() {
  const context = useContext(AuthContext);
  if (!context) {
    throw new Error('useAuth must be used within an AuthProvider');
  }
  return context;
}

export default AuthContext;

