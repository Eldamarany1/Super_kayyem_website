import { useState, useEffect, useMemo, useCallback } from 'react';
import { useParams, useLocation, Link } from 'react-router-dom';
import { useAuth } from '../context/AuthContext';
import { STORIES as fallbackStories } from '../data/stories';
import StarRating from '../components/ui/StarRating';
import FlipbookReader from '../components/ui/FlipbookReader';
import '../styles/StoryPage.css';

export function StoryPage() {
  const { id } = useParams();
  const location = useLocation();
  const { isAuthenticated, token, ownsStory, isPremiumActive, purchasedStoryIds, purchaseStory } = useAuth();

  const storyId = useMemo(() => parseInt(id, 10), [id]);
  const [story, setStory] = useState(null);
  const [loading, setLoading] = useState(!isNaN(storyId));
  const [purchasing, setPurchasing] = useState(false);
  const [purchaseFeedback, setPurchaseFeedback] = useState({ type: '', text: '' });
  const [pdfDownloadError, setPdfDownloadError] = useState('');

  const loadStory = useCallback(async (sid) => {
    try {
      const res = await fetch(`/api/stories/${sid}`);
      if (!res.ok) throw new Error('Story not found');
      const data = await res.json();
      if (data && data.id) {
        const fallback = fallbackStories.find((s) => s.id === sid);
        setStory({
          ...fallback,
          ...data,
          pages: (data.pages && data.pages.length > 0) ? data.pages : (fallback?.pages || []),
        });
      } else {
        setStory(fallbackStories.find((s) => s.id === sid) || null);
      }
    } catch {
      setStory(fallbackStories.find((s) => s.id === sid) || null);
    } finally {
      setLoading(false);
    }
  }, []);

  // Data-fetching effect — setState in async callback is the standard pattern
  useEffect(() => {
    if (isNaN(storyId)) return;
    setPurchaseFeedback({ type: '', text: '' });
    loadStory(storyId); // eslint-disable-line react-hooks/set-state-in-effect
  }, [storyId, loadStory]);

  const handlePurchaseStory = useCallback(async () => {
    if (!story || !purchaseStory || purchasing) {
      return { success: false, error: 'تعذر إتمام عملية الشراء حالياً.' };
    }
    setPurchasing(true);
    setPurchaseFeedback({ type: '', text: '' });
    try {
      const result = await purchaseStory(story);
      if (result?.success) {
        setPurchaseFeedback({
          type: 'success',
          text: result.message || 'تم شراء القصة بنجاح! أصبحت القصة متاحة لك كاملة للأبد.',
        });
      } else {
        setPurchaseFeedback({
          type: 'error',
          text: result?.error || 'تعذر إتمام شراء القصة حالياً.',
        });
      }
      return result;
    } catch (err) {
      const msg = err?.message || 'حدث خطأ أثناء إتمام الشراء.';
      setPurchaseFeedback({ type: 'error', text: msg });
      return { success: false, error: msg };
    } finally {
      setPurchasing(false);
    }
  }, [story, purchaseStory, purchasing]);

  if (loading) {
    return (
      <section id="story" className="story-page-section">
        <div className="container" style={{ textAlign: 'center', padding: '80px 0' }}>
          <p style={{ fontSize: '1.2rem', color: 'var(--text-secondary)' }}>جاري تحميل القصة...</p>
        </div>
      </section>
    );
  }

  if (!story) {
    return (
      <section id="story" className="story-page-section">
        <div className="container" style={{ textAlign: 'center', padding: '80px 0' }}>
          <h2 style={{ marginBottom: '16px' }}>عذراً، لم يتم العثور على القصة</h2>
          <p style={{ marginBottom: '24px' }}>ربما تم تغيير الرابط أو أن القصة غير متوفرة حالياً.</p>
          <Link
            to="/library"
            viewTransition
            className="btn btn-primary"
          >
            العودة إلى المكتبة
          </Link>
        </div>
      </section>
    );
  }

  const isFree = story.isFree === true || story.IsFree === true;
  const isPurchased =
    story.id != null &&
    Array.isArray(purchasedStoryIds) &&
    purchasedStoryIds.some((pid) => String(pid) === String(story.id));
  const isGuestLocked = !isAuthenticated && !isFree;
  const hasFullAccess =
    (isAuthenticated && isFree) ||
    Boolean(isPremiumActive) ||
    isPurchased;
  const canBuyIndividually =
    isAuthenticated && !isPremiumActive && !isFree && !isPurchased;

  const category = story.category || story.valueLearned || '';
  const priceNum = parseFloat(story.price ?? 0);
  const priceFormatted = Number.isFinite(priceNum)
    ? priceNum % 1 === 0
      ? String(priceNum)
      : priceNum.toFixed(2)
    : '0';
  const cover = story.coverImage || story.coverImageUrl || story.CoverImage || story.CoverImageUrl || '';
  const isPaidStory = Number(story.price ?? 0) > 0;
  const pdf = !isPaidStory ? (story.pdfUrl || story.PdfUrl || '') : '';
  const hasPdf = Boolean(story.hasPdf || story.HasPdf || pdf);
  const canAccessPdf = hasPdf && (!isPaidStory || (Boolean(token) && ownsStory(story.id)));
  const age = story.targetAge || story.targetAgeGroup;

  const currentPath = location.pathname || `/story/${story.id}`;
  const encodedRedirect = encodeURIComponent(currentPath);

  // Paywall mode & sample limit for FlipbookReader
  const paywallMode = hasFullAccess
    ? null
    : !isAuthenticated && isFree
    ? 'guest-free'
    : 'free-paid';

  const knownPageCount =
    Array.isArray(story.pages) && story.pages.length > 0
      ? story.pages.length
      : Number(story.pageCount) || 0;

  // For PDF stories, let FlipbookReader calculate 25% from the actual PDF page count
  const maxAllowedPages = hasFullAccess
    ? null
    : hasPdf || knownPageCount <= 0
    ? undefined
    : Math.max(1, Math.ceil(knownPageCount * 0.25));

  const handleOpenAuthorizedPdf = async () => {
    setPdfDownloadError('');
    if (!token) {
      setPdfDownloadError('يرجى تسجيل الدخول لفتح ملف PDF');
      return;
    }

    try {
      const res = await fetch(`/api/stories/${story.id}/pdf`, {
        headers: { Authorization: `Bearer ${token}` },
      });
      if (!res.ok) {
        setPdfDownloadError(res.status === 403 ? 'هذه القصة المدفوعة غير مملوكة لحسابك' : 'تعذر تحميل ملف PDF');
        return;
      }
      const blob = await res.blob();
      const blobUrl = URL.createObjectURL(blob);
      window.open(blobUrl, '_blank', 'noopener,noreferrer');
      setTimeout(() => URL.revokeObjectURL(blobUrl), 60000);
    } catch {
      setPdfDownloadError('تعذر تحميل ملف PDF');
    }
  };

  return (
    <section id="story" className="story-page-section">
      <div className="container">
        {/* Story Header & Details */}
        <div className="story-header story-header-layout">
          <div
            className={`story-banner img-placeholder story-cover-banner${
              cover ? ' story-cover-banner--has-image' : ''
            }`}
            style={{
              backgroundImage: cover ? `url(${cover})` : undefined,
              backgroundSize: 'cover',
              backgroundPosition: 'center',
            }}
          >
            {!cover && 'غلاف القصة'}
          </div>

          <div className="story-info story-info-col">
            <div className="story-nav-back">
              <Link
                to="/library"
                viewTransition
                className="btn btn-outline"
              >
                ← العودة إلى قصصنا
              </Link>
            </div>

            <h1>{story.title}</h1>

            <div className="story-meta">
              {age && (
                <span className="tag">العمر: {age} سنوات</span>
              )}
              {category && (
                <span className="tag tag-blue">القيمة: {category}</span>
              )}
              <span className="tag">
                ⭐ {story.rating != null ? `${Number(story.rating).toFixed(1)} / 5` : '—'}
              </span>
              {isFree ? (
                <span className="tag story-status-tag story-status-tag--free">
                  مجانية
                </span>
              ) : isPremiumActive ? (
                <span className="tag story-status-tag story-status-tag--premium">
                  متاحة باشتراكك
                </span>
              ) : isPurchased ? (
                <span className="tag story-status-tag story-status-tag--owned">
                  مملوكة لك للأبد
                </span>
              ) : (
                <span className="tag tag-yellow">{priceFormatted} ج.م</span>
              )}

              {hasPdf && (
                <span className="tag story-status-tag story-status-tag--pdf">
                  📄 نسخة PDF متوفرة
                </span>
              )}
            </div>

            <p className="story-description">{story.description}</p>

            {/* Interactive User Rating System */}
            <StarRating
              storyId={story.id}
              currentRating={story.rating}
              onRatingUpdated={(newRating) =>
                setStory((prev) => (prev ? { ...prev, rating: newRating } : prev))
              }
            />

            {purchaseFeedback.text && (
              <div
                className={`story-purchase-feedback story-purchase-feedback--${purchaseFeedback.type}`}
                role="status"
              >
                {purchaseFeedback.text}
              </div>
            )}

            {/* Logged-in Free User on Unpurchased Paid Story: Upgrade or Buy Bar */}
            {canBuyIndividually && (
              <div className="story-upgrade-bar">
                <Link to="/plans" className="story-btn-premium">
                  👑 اشترك في سوبر قيم بلس (149 ج.م/شهرياً) لفتح كل القصص
                </Link>
                <button
                  type="button"
                  onClick={handlePurchaseStory}
                  disabled={purchasing}
                  className="story-btn-buy-single"
                >
                  {purchasing
                    ? 'جاري إتمام الشراء...'
                    : `شراء هذه القصة فقط (${priceFormatted} ج.م)`}
                </button>
              </div>
            )}

            {/* PDF access: authorized proxy endpoint for paid stories, direct link for free stories */}
            {hasFullAccess && canAccessPdf && (
              <div style={{ marginTop: '16px' }}>
                {isPaidStory || !pdf ? (
                  <button
                    type="button"
                    onClick={handleOpenAuthorizedPdf}
                    className="btn btn-primary story-pdf-download-btn"
                  >
                    <span>📄</span>
                    <span>قراءة أو تحميل ملف PDF</span>
                  </button>
                ) : (
                  <a
                    href={pdf}
                    target="_blank"
                    rel="noopener noreferrer"
                    className="btn btn-primary story-pdf-download-btn"
                  >
                    <span>📄</span>
                    <span>قراءة أو تحميل ملف PDF</span>
                  </a>
                )}
                {pdfDownloadError && (
                  <p style={{ color: '#b91c1c', marginTop: '8px', fontSize: '0.9rem' }}>{pdfDownloadError}</p>
                )}
              </div>
            )}
          </div>
        </div>

        {/* Reader Section: Blocked for Guests on Paid Stories, otherwise FlipbookReader */}
        <div className="story-reader-container">
          {isGuestLocked ? (
            <div className="story-login-gate-card" role="region" aria-label="تسجيل الدخول مطلوب">
              <div className="story-login-gate-card__icon">🔒</div>
              <h2 className="story-login-gate-card__title">هذه القصة مخصصة للأعضاء</h2>
              <p className="story-login-gate-card__text">
                يرجى تسجيل الدخول أو إنشاء حساب مجاني لتتمكن من تصفح عينة القصة أو الاشتراك.
              </p>
              <div className="story-login-gate-card__actions">
                <Link
                  to={`/login?redirect=${encodedRedirect}`}
                  className="story-gate-btn story-gate-btn--primary"
                >
                  تسجيل الدخول
                </Link>
                <Link
                  to={`/signup?redirect=${encodedRedirect}`}
                  className="story-gate-btn story-gate-btn--secondary"
                >
                  إنشاء حساب مجاني
                </Link>
              </div>
              <Link to="/plans" className="story-login-gate-card__plans-link">
                استكشف مزايا اشتراك سوبر قيم بلس (149 ج.م/شهرياً) ←
              </Link>
            </div>
          ) : (
            <FlipbookReader
              story={story}
              maxAllowedPages={maxAllowedPages}
              paywallMode={paywallMode}
              storyPrice={story.price}
              storyId={story.id}
              storyTitle={story.title}
              onPurchaseStory={canBuyIndividually ? handlePurchaseStory : undefined}
              currentPath={currentPath}
              isPurchasing={purchasing}
              purchaseError={purchaseFeedback.type === 'error' ? purchaseFeedback.text : ''}
            />
          )}
        </div>
      </div>
    </section>
  );
}

export default StoryPage;
