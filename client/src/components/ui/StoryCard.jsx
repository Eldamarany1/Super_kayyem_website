import { useState } from 'react';
import { useAuth } from '../../context/AuthContext';
import '../../styles/StoryCard.css';

export function StoryCard({ story, onClick }) {
  const [imgError, setImgError] = useState(false);
  const { isAuthenticated, isPremiumActive, purchasedStoryIds } = useAuth();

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

  const category = story.category || story.valueLearned || '';
  const priceNum = parseFloat(story.price ?? 0);
  const priceFormatted = Number.isFinite(priceNum)
    ? priceNum % 1 === 0
      ? String(priceNum)
      : priceNum.toFixed(2)
    : '0';
  const cover = story.coverImage || story.coverImageUrl || story.CoverImage || story.CoverImageUrl || '';
  const hasPdf = Boolean(story.pdfUrl || story.PdfUrl);
  const age = story.targetAge || story.targetAgeGroup;

  // Badge label & modifier strictly matching access control matrix
  let badgeText = `${priceFormatted} ج.م`;
  let badgeModifier = '';
  if (isFree) {
    badgeText = 'مجانية';
    badgeModifier = ' story-card__price-badge--free';
  } else if (isPremiumActive) {
    badgeText = 'متاحة باشتراكك';
    badgeModifier = ' story-card__price-badge--premium';
  } else if (isPurchased) {
    badgeText = 'مملوكة لك';
    badgeModifier = ' story-card__price-badge--owned';
  }

  let hoverLabel = 'عرض التفاصيل ←';
  if (isGuestLocked) {
    hoverLabel = 'سجل دخولك للمتابعة ←';
  } else if (!isAuthenticated && isFree) {
    hoverLabel = 'تصفح عينة مجانية ←';
  } else if (!hasFullAccess) {
    hoverLabel = 'تصفح العينة (25%) ←';
  } else {
    hoverLabel = 'اقرأ القصة الآن ←';
  }

  const handleKeyDown = (e) => {
    if (e.key === 'Enter' || e.key === ' ') {
      e.preventDefault();
      if (onClick) onClick(story);
    }
  };

  return (
    <article
      className="story-card"
      role="button"
      tabIndex={0}
      onClick={() => onClick && onClick(story)}
      onKeyDown={handleKeyDown}
      aria-label={`عرض تفاصيل قصة ${story.title}`}
    >
      <div className="story-card__cover">
        {cover && !imgError ? (
          <img
            src={cover}
            alt={story.title}
            className="story-card__cover-img"
            loading="lazy"
            onError={() => setImgError(true)}
          />
        ) : (
          <div className="story-card__cover-placeholder">📖</div>
        )}

        <span className={`story-card__price-badge${badgeModifier}`}>
          {badgeText}
        </span>

        {category && (
          <span className="story-card__category-badge">
            {category}
          </span>
        )}

        {isGuestLocked && (
          <span className="story-card__lock-badge" title="يتطلب تسجيل الدخول">
            🔒 للأعضاء
          </span>
        )}

        {hasPdf && (
          <span className="story-card__pdf-badge" title="متوفر نسخة PDF إلكترونية">
            📄 PDF
          </span>
        )}

        <div className="story-card__hover-overlay">
          <span className="story-card__hover-label">
            {hoverLabel}
          </span>
        </div>
      </div>

      <div className="story-card__info">
        <h3 className="story-card__title">{story.title}</h3>
        {story.description && (
          <p className="story-card__description">{story.description}</p>
        )}

        <div className="story-card__meta">
          <span className="story-card__age">
            {age ? `العمر: ${age} سنوات` : ''}
          </span>
          <span className="story-card__rating">
            ⭐ {story.rating != null ? Number(story.rating).toFixed(1) : '—'}
          </span>
        </div>
      </div>
    </article>
  );
}

export default StoryCard;
