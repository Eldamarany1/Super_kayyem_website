// ============================================================
//  StoryDetailsModal.jsx — Story details modal
//  Enforces SuperKayyem Plus access control matrix
// ============================================================
import { useState, useEffect, useCallback } from 'react';
import { useNavigate } from 'react-router-dom';
import { useAuth } from '../../context/AuthContext';
import StarRating from './StarRating';
import '../../styles/StoryDetailsModal.css';

export function StoryDetailsModal({ story, onClose }) {
  const navigate = useNavigate();
  const { isAuthenticated, isPremiumActive, purchasedStoryIds, purchaseStory } = useAuth();
  const [visible, setVisible] = useState(false);
  const [imgError, setImgError] = useState(false);
  const [liveRating, setLiveRating] = useState(story?.rating);
  const [purchasing, setPurchasing] = useState(false);
  const [purchaseFeedback, setPurchaseFeedback] = useState({ type: '', text: '' });

  // Animate in
  useEffect(() => {
    const frameId = requestAnimationFrame(() => setVisible(true));
    return () => cancelAnimationFrame(frameId);
  }, []);

  const handleClose = useCallback(() => {
    setVisible(false);
    setTimeout(onClose, 250);
  }, [onClose]);

  // ESC key close
  useEffect(() => {
    const handleKeyDown = (e) => {
      if (e.key === 'Escape') {
        handleClose();
      }
    };
    document.addEventListener('keydown', handleKeyDown);
    return () => document.removeEventListener('keydown', handleKeyDown);
  }, [handleClose]);

  // Scroll lock on body
  useEffect(() => {
    const originalOverflow = document.body.style.overflow;
    document.body.style.overflow = 'hidden';
    return () => {
      document.body.style.overflow = originalOverflow;
    };
  }, []);

  if (!story) return null;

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

  const storyPath = `/story/${story.id}`;
  const encodedRedirect = encodeURIComponent(storyPath);

  const navigateWithTransition = (to) => {
    handleClose();
    if (document.startViewTransition) {
      document.startViewTransition(() => {
        navigate(to);
      });
    } else {
      navigate(to);
    }
  };

  const handleRead = () => navigateWithTransition(storyPath);

  const handlePurchase = async () => {
    if (purchasing || !purchaseStory) return;
    setPurchasing(true);
    setPurchaseFeedback({ type: '', text: '' });
    try {
      const result = await purchaseStory(story);
      if (result?.success) {
        setPurchaseFeedback({
          type: 'success',
          text: result.message || 'تم شراء القصة بنجاح! أصبحت متاحة لك للأبد.',
        });
      } else {
        setPurchaseFeedback({
          type: 'error',
          text: result?.error || 'تعذر إتمام عملية الشراء حالياً.',
        });
      }
    } catch (err) {
      setPurchaseFeedback({
        type: 'error',
        text: err?.message || 'حدث خطأ أثناء شراء القصة.',
      });
    } finally {
      setPurchasing(false);
    }
  };

  const priceNum = parseFloat(story.price ?? 0);
  const priceFormatted = Number.isFinite(priceNum)
    ? priceNum % 1 === 0
      ? String(priceNum)
      : priceNum.toFixed(2)
    : '0';
  const category = story.category || story.valueLearned || '';
  const cover = story.coverImage || story.coverImageUrl || story.CoverImage || story.CoverImageUrl || '';
  const pdf = story.pdfUrl || story.PdfUrl || '';
  const age = story.targetAge || story.targetAgeGroup;

  let badgeText = `${priceFormatted} ج.م`;
  let badgeClass = 'sdm-cover-badge sdm-cover-badge--price';
  if (isFree) {
    badgeText = 'مجانية';
    badgeClass = 'sdm-cover-badge sdm-cover-badge--free';
  } else if (isPremiumActive) {
    badgeText = 'متاحة باشتراكك';
    badgeClass = 'sdm-cover-badge sdm-cover-badge--premium';
  } else if (isPurchased) {
    badgeText = 'مملوكة لك للأبد';
    badgeClass = 'sdm-cover-badge sdm-cover-badge--owned';
  }

  return (
    <div
      dir="rtl"
      role="presentation"
      onClick={(e) => {
        if (e.target === e.currentTarget) handleClose();
      }}
      className={`sdm-backdrop${visible ? ' sdm-backdrop--visible' : ''}`}
    >
      <div
        role="dialog"
        aria-modal="true"
        aria-labelledby="sdm-story-title"
        className={`sdm-panel${!visible ? ' sdm-panel--out' : ''}`}
      >
        {/* Cover Section */}
        <div className="sdm-cover">
          {cover && !imgError ? (
            <img
              src={cover}
              alt={story.title}
              className="sdm-cover__img"
              onError={() => setImgError(true)}
            />
          ) : (
            <div className="sdm-cover__placeholder">📖</div>
          )}

          {/* Gradient fade */}
          <div className="sdm-cover__gradient" />

          {/* Close button */}
          <button
            type="button"
            onClick={handleClose}
            aria-label="إغلاق النافذة"
            className="sdm-close-btn"
          >
            ✕
          </button>

          {/* Price / Access Status badge */}
          <div className={badgeClass}>
            {badgeText}
          </div>
        </div>

        {/* Content Section */}
        <div className="sdm-content">
          <h2 id="sdm-story-title" className="sdm-title">{story.title}</h2>

          {/* Meta Chips */}
          <div className="sdm-meta">
            {age && (
              <span className="sdm-chip sdm-chip--age">
                🧒 العمر: {age} سنوات
              </span>
            )}
            {category && (
              <span className="sdm-chip sdm-chip--value">
                💡 القيمة: {category}
              </span>
            )}
            <span className="sdm-chip sdm-chip--age">
              ⭐ {liveRating != null ? `${Number(liveRating).toFixed(1)} / 5` : '—'}
            </span>
            {story.pageCount && (
              <span className="sdm-chip sdm-chip--pages">
                📄 {story.pageCount} صفحة
              </span>
            )}
            {pdf && (
              <span className="sdm-chip sdm-chip--pdf">
                📄 نسخة إلكترونية (PDF)
              </span>
            )}
          </div>

          {story.description && (
            <p className="sdm-description">{story.description}</p>
          )}

          {/* Interactive Rating Component */}
          <StarRating
            storyId={story.id}
            currentRating={liveRating}
            onRatingUpdated={(newRating) => setLiveRating(newRating)}
          />

          {purchaseFeedback.text && (
            <div
              className={`sdm-feedback sdm-feedback--${purchaseFeedback.type}`}
              role="status"
            >
              {purchaseFeedback.text}
            </div>
          )}

          {/* Access-Controlled Action Area */}
          <div className="sdm-actions">
            {isGuestLocked ? (
              <div className="sdm-login-gate">
                <div className="sdm-login-gate__icon">🔒</div>
                <p className="sdm-login-gate__text">
                  يرجى تسجيل الدخول أو إنشاء حساب مجاني لتتمكن من تصفح عينة القصة أو الاشتراك.
                </p>
                <div className="sdm-login-gate__btns">
                  <button
                    type="button"
                    onClick={() => navigateWithTransition(`/login?redirect=${encodedRedirect}`)}
                    className="sdm-btn-read-full"
                  >
                    تسجيل الدخول
                  </button>
                  <button
                    type="button"
                    onClick={() => navigateWithTransition(`/signup?redirect=${encodedRedirect}`)}
                    className="sdm-btn-secondary"
                  >
                    إنشاء حساب مجاني
                  </button>
                </div>
              </div>
            ) : (
              <>
                <button
                  type="button"
                  id="story-modal-read-btn"
                  onClick={handleRead}
                  className="sdm-btn-read-full"
                >
                  <span className="sdm-btn-read-full__icon">📖</span>
                  {hasFullAccess
                    ? isFree && isAuthenticated
                      ? 'اقرأ القصة كاملة مجاناً'
                      : 'اقرأ القصة كاملة'
                    : 'تصفح العينة المجانية (25%)'}
                </button>

                {!isAuthenticated && isFree && (
                  <button
                    type="button"
                    onClick={() => navigateWithTransition(`/login?redirect=${encodedRedirect}`)}
                    className="sdm-btn-secondary"
                  >
                    سجل دخولك مجاناً لقراءة القصة كاملة
                  </button>
                )}

                {canBuyIndividually && (
                  <>
                    <button
                      type="button"
                      onClick={() => navigateWithTransition('/plans')}
                      className="sdm-btn-premium"
                    >
                      👑 اشترك في سوبر قيم بلس (149 ج.م/شهرياً) لفتح كل القصص
                    </button>
                    <button
                      type="button"
                      onClick={handlePurchase}
                      disabled={purchasing}
                      className="sdm-btn-secondary"
                    >
                      {purchasing
                        ? 'جاري إتمام الشراء...'
                        : `شراء هذه القصة فقط (${priceFormatted} ج.م)`}
                    </button>
                  </>
                )}

                {hasFullAccess && pdf && (
                  <a
                    href={pdf}
                    target="_blank"
                    rel="noopener noreferrer"
                    className="sdm-btn-read-full sdm-btn-pdf"
                  >
                    <span className="sdm-btn-read-full__icon">📄</span>
                    تحميل / قراءة ملف PDF
                  </a>
                )}
              </>
            )}
          </div>
        </div>
      </div>
    </div>
  );
}

export default StoryDetailsModal;
