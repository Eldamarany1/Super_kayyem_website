import { createContext, useContext, useState, useEffect, useCallback, useMemo } from 'react';

const AuthContext = createContext(null);

const STORAGE_KEY = 'super_kayyem_user';
const TOKEN_STORAGE_KEY = 'super_kayyem_token';

function sanitizeUserProfile(userData) {
  if (!userData) return null;
  const { password, Password, token, Token, ...safeProfile } = userData;
  return safeProfile;
}

function extractPurchasedStories(rawUser) {
  const list = rawUser?.purchasedStories ?? rawUser?.PurchasedStories ?? [];
  if (!Array.isArray(list)) return [];
  return list
    .filter(Boolean)
    .map((item) => ({
      storyId: item.storyId ?? item.StoryId ?? item.id,
      storyTitle: item.storyTitle ?? item.StoryTitle ?? item.title ?? '',
      pricePaid: Number(item.pricePaid ?? item.PricePaid ?? 0),
      purchasedAt: item.purchasedAt ?? item.PurchasedAt ?? null,
    }))
    .filter((item) => item.storyId !== undefined && item.storyId !== null);
}

function extractPurchasedStoryIds(rawUser, normalizedStories) {
  const ids = new Set();

  const rawIds = rawUser?.purchasedStoryIds ?? rawUser?.PurchasedStoryIds ?? [];
  if (Array.isArray(rawIds)) {
    rawIds.forEach((id) => {
      if (id !== undefined && id !== null && String(id).trim() !== '') {
        ids.add(String(id));
      }
    });
  }

  (normalizedStories ?? []).forEach((item) => {
    if (item.storyId !== undefined && item.storyId !== null && String(item.storyId).trim() !== '') {
      ids.add(String(item.storyId));
    }
  });

  return Array.from(ids);
}

function computeIsPremiumActive(rawUser) {
  if (!rawUser) return false;
  const rawTier = rawUser.subscriptionTier ?? rawUser.SubscriptionTier ?? 'Free';
  const tier = String(rawTier).toLowerCase();
  const expiresAt = rawUser.subscriptionExpiresAt ?? rawUser.SubscriptionExpiresAt ?? null;

  if (tier === 'premium' && expiresAt) {
    const expTime = new Date(expiresAt).getTime();
    if (!Number.isNaN(expTime)) {
      return expTime > Date.now();
    }
  }

  if (tier !== 'premium') {
    return false;
  }

  return rawUser.isPremiumActive === true || rawUser.IsPremiumActive === true;
}

export function normalizeUser(rawUser) {
  if (!rawUser || typeof rawUser !== 'object') return null;

  const rawTier = rawUser.subscriptionTier ?? rawUser.SubscriptionTier ?? 'Free';
  const subscriptionTier = String(rawTier).toLowerCase() === 'premium' ? 'Premium' : 'Free';
  const subscriptionExpiresAt = rawUser.subscriptionExpiresAt ?? rawUser.SubscriptionExpiresAt ?? null;
  const subscriptionStartedAt = rawUser.subscriptionStartedAt ?? rawUser.SubscriptionStartedAt ?? null;
  const subscriptionPricePaid = Number(rawUser.subscriptionPricePaid ?? rawUser.SubscriptionPricePaid ?? 0);
  const purchasedStories = extractPurchasedStories(rawUser);
  const purchasedStoryIds = extractPurchasedStoryIds(rawUser, purchasedStories);
  const ownedStoryIds = Array.isArray(rawUser.ownedStoryIds ?? rawUser.OwnedStoryIds)
    ? (rawUser.ownedStoryIds ?? rawUser.OwnedStoryIds)
    : [];
  const isPremiumActive = computeIsPremiumActive({
    subscriptionTier,
    subscriptionExpiresAt,
    isPremiumActive: rawUser.isPremiumActive ?? rawUser.IsPremiumActive,
  });

  return {
    ...rawUser,
    subscriptionTier,
    subscriptionStartedAt,
    subscriptionExpiresAt,
    subscriptionPricePaid,
    isPremiumActive,
    purchasedStories,
    purchasedStoryIds,
    ownedStoryIds,
  };
}

function isOfflineResponse(res) {
  return res.status === 502 || res.status === 503 || res.status === 504;
}

async function safeParseJson(res) {
  try {
    return await res.json();
  } catch {
    return null;
  }
}

export function AuthProvider({ children }) {
  const [user, setUser] = useState(() => {
    try {
      const saved = localStorage.getItem(STORAGE_KEY);
      return saved ? normalizeUser(sanitizeUserProfile(JSON.parse(saved))) : null;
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

  const persistUser = useCallback((nextRawUser) => {
    const normalized = nextRawUser ? normalizeUser(sanitizeUserProfile(nextRawUser)) : null;
    setUser(normalized);
    if (normalized) {
      localStorage.setItem(STORAGE_KEY, JSON.stringify(normalized));
    } else {
      localStorage.removeItem(STORAGE_KEY);
    }
    return normalized;
  }, []);

  const logout = useCallback(() => {
    persistUser(null);
    setToken(null);
    sessionStorage.removeItem(TOKEN_STORAGE_KEY);
  }, [persistUser]);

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
        const freshUser = await safeParseJson(res);
        if (freshUser) {
          persistUser(freshUser);
        }
      }
    } catch (err) {
      console.warn('Could not refresh user session from server:', err);
    }
  }, [user?.id, token, logout, persistUser]);

  // Run refresh on initial load if user is logged in
  useEffect(() => {
    if (user?.id && token) {
      refreshUser();
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const login = useCallback(
    (userData, explicitToken = null) => {
      const jwt = explicitToken || userData?.token || userData?.Token || null;
      const saved = persistUser(userData);
      if (jwt) {
        setToken(jwt);
        sessionStorage.setItem(TOKEN_STORAGE_KEY, jwt);
      }
      return saved;
    },
    [persistUser]
  );

  const updateUser = useCallback((updatedData) => {
    setUser((prev) => {
      const merged = normalizeUser(sanitizeUserProfile({ ...(prev || {}), ...updatedData }));
      if (merged) {
        localStorage.setItem(STORAGE_KEY, JSON.stringify(merged));
      }
      return merged;
    });
  }, []);

  const subscriptionTier = user?.subscriptionTier ?? 'Free';
  const subscriptionExpiresAt = user?.subscriptionExpiresAt ?? null;
  const purchasedStories = useMemo(() => user?.purchasedStories ?? [], [user?.purchasedStories]);
  const purchasedStoryIds = useMemo(() => user?.purchasedStoryIds ?? [], [user?.purchasedStoryIds]);
  const isPremiumActive = useMemo(
    () =>
      computeIsPremiumActive({
        subscriptionTier: user?.subscriptionTier,
        subscriptionExpiresAt: user?.subscriptionExpiresAt,
        isPremiumActive: user?.isPremiumActive,
      }),
    [user?.subscriptionTier, user?.subscriptionExpiresAt, user?.isPremiumActive]
  );

  // Check if current user owns a story (via permanent purchase or legacy ownedStoryIds)
  const ownsStory = useCallback(
    (storyId) => {
      if (!user) return false;
      if (purchasedStoryIds.includes(String(storyId))) return true;
      const ids = user.ownedStoryIds || user.OwnedStoryIds || [];
      return ids.includes(Number(storyId)) || ids.includes(String(storyId));
    },
    [user, purchasedStoryIds]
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
          const err = await safeParseJson(res);
          throw new Error(err?.error || 'فشل إضافة القصة');
        }
        const data = await safeParseJson(res);
        updateUser({ ownedStoryIds: data?.ownedStoryIds ?? [] });
        return { success: true, ownedStoryIds: data?.ownedStoryIds ?? [] };
      } catch (err) {
        return { success: false, error: err.message };
      }
    },
    [user?.id, token, updateUser]
  );

  // Activate SuperKayyem Plus monthly demo subscription
  const activateDemoSubscription = useCallback(
    async (payload = {}) => {
      if (!user?.id) {
        return { success: false, error: 'يجب تسجيل الدخول أولاً للاشتراك في سوبر قيم بلس' };
      }

      const applyLocalActivation = () => {
        const now = new Date();
        const expires = new Date(now.getTime() + 30 * 24 * 60 * 60 * 1000);
        const updated = persistUser({
          ...user,
          subscriptionTier: 'Premium',
          subscriptionStartedAt: now.toISOString(),
          subscriptionExpiresAt: expires.toISOString(),
          subscriptionPricePaid: 149,
          isPremiumActive: true,
        });
        return {
          success: true,
          message: 'تم تفعيل اشتراك سوبر قيم بلس بنجاح (وضع تجريبي)',
          account: updated,
          demoFallback: true,
        };
      };

      try {
        const res = await fetch(`/api/accounts/${user.id}/subscribe`, {
          method: 'POST',
          headers: {
            'Content-Type': 'application/json',
            ...(token ? { Authorization: `Bearer ${token}` } : {}),
          },
          body: JSON.stringify(payload || {}),
        });

        if (isOfflineResponse(res)) {
          return applyLocalActivation();
        }

        const data = await safeParseJson(res);
        if (!res.ok) {
          if (res.status >= 500 && !data?.error) {
            return applyLocalActivation();
          }
          return {
            success: false,
            error: data?.error || 'تعذر تفعيل الاشتراك حالياً، يرجى المحاولة لاحقاً',
          };
        }

        if (data?.account) {
          const updated = persistUser({ ...user, ...data.account });
          return {
            success: true,
            message: data.message || 'تم تفعيل اشتراك سوبر قيم بلس بنجاح',
            account: updated,
            demoFallback: false,
          };
        }

        return applyLocalActivation();
      } catch (err) {
        console.warn('Backend unavailable during subscribe, falling back to local demo state:', err);
        return applyLocalActivation();
      }
    },
    [user, token, persistUser]
  );

  // Cancel SuperKayyem Plus subscription while permanently preserving purchasedStoryIds
  const cancelSubscription = useCallback(async () => {
    if (!user?.id) {
      return { success: false, error: 'يجب تسجيل الدخول أولاً' };
    }

    const applyLocalCancellation = () => {
      const preservedStories = extractPurchasedStories(user);
      const preservedIds = extractPurchasedStoryIds(user, preservedStories);
      const updated = persistUser({
        ...user,
        subscriptionTier: 'Free',
        subscriptionExpiresAt: null,
        isPremiumActive: false,
        purchasedStories: preservedStories,
        purchasedStoryIds: preservedIds,
      });
      return {
        success: true,
        message: 'تم إلغاء الاشتراك بنجاح، وستظل قصصك المشتراة متاحة لك دائماً',
        account: updated,
        demoFallback: true,
      };
    };

    try {
      const res = await fetch(`/api/accounts/${user.id}/cancel-subscription`, {
        method: 'POST',
        headers: token ? { Authorization: `Bearer ${token}` } : undefined,
      });

      if (isOfflineResponse(res)) {
        return applyLocalCancellation();
      }

      const data = await safeParseJson(res);
      if (!res.ok) {
        if (res.status >= 500 && !data?.error) {
          return applyLocalCancellation();
        }
        return {
          success: false,
          error: data?.error || 'تعذر إلغاء الاشتراك حالياً، يرجى المحاولة لاحقاً',
        };
      }

      if (data?.account) {
        const preservedStories = extractPurchasedStories(user);
        const serverStories = extractPurchasedStories(data.account);
        const mergedStories = serverStories.length >= preservedStories.length ? serverStories : preservedStories;
        const mergedIds = Array.from(
          new Set([
            ...extractPurchasedStoryIds(user, preservedStories),
            ...extractPurchasedStoryIds(data.account, serverStories),
          ])
        );

        const updated = persistUser({
          ...user,
          ...data.account,
          subscriptionTier: 'Free',
          subscriptionExpiresAt: null,
          isPremiumActive: false,
          purchasedStories: mergedStories,
          purchasedStoryIds: mergedIds,
        });

        return {
          success: true,
          message: data.message || 'تم إلغاء الاشتراك بنجاح، وستظل قصصك المشتراة متاحة لك دائماً',
          account: updated,
          demoFallback: false,
        };
      }

      return applyLocalCancellation();
    } catch (err) {
      console.warn('Backend unavailable during cancel-subscription, falling back to local state:', err);
      return applyLocalCancellation();
    }
  }, [user, token, persistUser]);

  // Purchase an individual story permanently (blocked for active Premium subscribers)
  const purchaseStory = useCallback(
    async (story) => {
      if (!user?.id) {
        return { success: false, error: 'يجب تسجيل الدخول أولاً لإتمام شراء القصة' };
      }

      if (isPremiumActive) {
        return {
          success: false,
          error: 'أنت مشترك بالفعل في الباقة الشهرية وجميع القصص متاحة لك مجاناً',
        };
      }

      const storyId = story?.id ?? story?.Id;
      if (storyId === undefined || storyId === null) {
        return { success: false, error: 'بيانات القصة غير صالحة' };
      }

      const storyIdStr = String(storyId);
      const storyTitle = story?.title ?? story?.Title ?? '';
      const storyPrice = Number(story?.price ?? story?.Price ?? 0);

      const applyLocalPurchase = () => {
        const existingStories = extractPurchasedStories(user);
        const alreadyPurchased = existingStories.some((p) => String(p.storyId) === storyIdStr);
        const nextStories = alreadyPurchased
          ? existingStories
          : [
              ...existingStories,
              {
                storyId: Number.isNaN(Number(storyId)) ? storyId : Number(storyId),
                storyTitle,
                pricePaid: storyPrice,
                purchasedAt: new Date().toISOString(),
              },
            ];
        const nextIds = Array.from(
          new Set([...extractPurchasedStoryIds(user, existingStories), storyIdStr])
        );
        const existingOwned = Array.isArray(user.ownedStoryIds) ? user.ownedStoryIds : [];
        const numericId = Number(storyId);
        const nextOwned =
          !Number.isNaN(numericId) && !existingOwned.includes(numericId)
            ? [...existingOwned, numericId]
            : existingOwned;

        const updated = persistUser({
          ...user,
          purchasedStories: nextStories,
          purchasedStoryIds: nextIds,
          ownedStoryIds: nextOwned,
        });

        return {
          success: true,
          message: 'تم شراء القصة بنجاح وإضافتها إلى مكتبتك الدائمة (وضع تجريبي)',
          account: updated,
          purchasedStoryIds: nextIds,
          demoFallback: true,
        };
      };

      try {
        const res = await fetch(`/api/accounts/${user.id}/purchase-story/${storyId}`, {
          method: 'POST',
          headers: token ? { Authorization: `Bearer ${token}` } : undefined,
        });

        if (isOfflineResponse(res)) {
          return applyLocalPurchase();
        }

        const data = await safeParseJson(res);
        if (!res.ok) {
          if (res.status >= 500 && !data?.error) {
            return applyLocalPurchase();
          }
          return {
            success: false,
            error: data?.error || 'تعذر إتمام عملية الشراء حالياً',
          };
        }

        if (data?.account) {
          const updated = persistUser({
            ...user,
            ...data.account,
          });
          return {
            success: true,
            message: data.message || 'تم شراء القصة بنجاح وإضافتها إلى مكتبتك الدائمة',
            account: updated,
            purchasedStoryIds: updated.purchasedStoryIds,
            demoFallback: false,
          };
        }

        return applyLocalPurchase();
      } catch (err) {
        console.warn('Backend unavailable during purchase-story, falling back to local state:', err);
        return applyLocalPurchase();
      }
    },
    [user, token, isPremiumActive, persistUser]
  );

  const value = useMemo(
    () => ({
      user,
      token,
      isAuthenticated: Boolean(user && token),
      isPremiumActive,
      subscriptionTier,
      subscriptionExpiresAt,
      purchasedStories,
      purchasedStoryIds,
      login,
      logout,
      updateUser,
      refreshUser,
      ownsStory,
      ownStory,
      activateDemoSubscription,
      cancelSubscription,
      purchaseStory,
    }),
    [
      user,
      token,
      isPremiumActive,
      subscriptionTier,
      subscriptionExpiresAt,
      purchasedStories,
      purchasedStoryIds,
      login,
      logout,
      updateUser,
      refreshUser,
      ownsStory,
      ownStory,
      activateDemoSubscription,
      cancelSubscription,
      purchaseStory,
    ]
  );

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
