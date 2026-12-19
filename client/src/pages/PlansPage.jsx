import { useState, useEffect } from 'react';
import { Link, useNavigate } from 'react-router-dom';
import { useAuth } from '../context/AuthContext';
import '../styles/PlansPage.css';

const FREE_FEATURES = [
  'قراءة القصص المجانية بالكامل (بعد تسجيل الدخول).',
  'تصفح عينة مجانية (25%) من أي قصة مدفوعة.',
  'إمكانية شراء القصص بشكل منفرد وتظل ملكك للأبد.',
  'تصفح جميع المقالات التوعوية للآباء.',
];

const PREMIUM_FEATURES = [
  'وصول مجاني وغير محدود لجميع قصص المكتبة.',
  'تجربة قراءة ثلاثية الأبعاد (Flipbook) كاملة بدون أي قيود.',
  'دعم ملفات متعددة لأكثر من طفل داخل نفس الحساب.',
  'أولوية الوصول للقصص التربوية الجديدة فور صدورها.',
  'إمكانية إلغاء الاشتراك في أي وقت.',
];

function formatArabicDate(isoString) {
  if (!isoString) return 'غير محدد';
  const date = new Date(isoString);
  if (Number.isNaN(date.getTime())) return 'غير محدد';
  try {
    return new Intl.DateTimeFormat('ar-EG', {
      year: 'numeric',
      month: 'long',
      day: 'numeric',
    }).format(date);
  } catch {
    return date.toLocaleDateString('ar-EG');
  }
}

export function PlansPage() {
  const navigate = useNavigate();
  const {
    user,
    isAuthenticated,
    isPremiumActive,
    subscriptionExpiresAt,
    purchasedStoryIds,
    activateDemoSubscription,
    cancelSubscription,
  } = useAuth();

  const [checkoutOpen, setCheckoutOpen] = useState(false);
  const [cancelConfirmOpen, setCancelConfirmOpen] = useState(false);
  const [paymentMethod, setPaymentMethod] = useState('card');
  const [isSubmitting, setIsSubmitting] = useState(false);
  const [feedback, setFeedback] = useState(null);

  // Close modals on Escape key
  useEffect(() => {
    const handleKeyDown = (event) => {
      if (event.key === 'Escape') {
        if (!isSubmitting) {
          setCheckoutOpen(false);
          setCancelConfirmOpen(false);
        }
      }
    };
    if (checkoutOpen || cancelConfirmOpen) {
      document.addEventListener('keydown', handleKeyDown);
      document.body.style.overflow = 'hidden';
    }
    return () => {
      document.removeEventListener('keydown', handleKeyDown);
      document.body.style.overflow = '';
    };
  }, [checkoutOpen, cancelConfirmOpen, isSubmitting]);

  const handleConfirmDemoCheckout = async () => {
    setIsSubmitting(true);
    setFeedback(null);

    const result = await activateDemoSubscription({ paymentMethod });
    setIsSubmitting(false);

    if (result.success) {
      setCheckoutOpen(false);
      setFeedback({
        type: 'success',
        text: result.message || 'تم تفعيل اشتراك سوبر قيم بلس بنجاح! يمكنك الآن قراءة جميع القصص بلا حدود.',
      });
    } else {
      setFeedback({
        type: 'error',
        text: result.error || 'تعذر تفعيل الاشتراك حالياً، يرجى المحاولة مرة أخرى.',
      });
    }
  };

  const handleConfirmCancel = async () => {
    setIsSubmitting(true);
    setFeedback(null);

    const result = await cancelSubscription();
    setIsSubmitting(false);

    if (result.success) {
      setCancelConfirmOpen(false);
      setFeedback({
        type: 'info',
        text: result.message || 'تم إلغاء الاشتراك والعودة للباقة المجانية، مع الاحتفاظ بكل قصصك المشتراة بشكل دائم.',
      });
    } else {
      setFeedback({
        type: 'error',
        text: result.error || 'تعذر إلغاء الاشتراك حالياً، يرجى المحاولة مرة أخرى.',
      });
    }
  };

  return (
    <div className="plans-page fade-in">
      {/* Hero Header */}
      <section className="plans-hero">
        <div className="container plans-hero__inner">
          <span className="plans-hero__eyebrow">
            <span aria-hidden="true">👑</span>
            باقة سوبر قيم بلس — عرض الإطلاق الحصري
          </span>
          <h1 className="plans-hero__title">
            استثمر في بناء قيم طفلك — اختر الباقة المناسبة لأسرتك
          </h1>
          <p className="plans-hero__subtitle">
            قصص عربية تفاعلية ثلاثية الأبعاد تغرس القيم الأخلاقية والتربوية في قلوب أطفالك بأسلوب ممتع وآمن، مع حرية كاملة في الاشتراك أو الشراء المنفرد.
          </p>
        </div>
      </section>

      <div className="container plans-content">
        {/* Feedback Banner */}
        {feedback && (
          <div
            className={`plans-alert plans-alert--${feedback.type}`}
            role="status"
            aria-live="polite"
          >
            <div className="plans-alert__content">
              <span aria-hidden="true">
                {feedback.type === 'success' ? '🎉' : feedback.type === 'info' ? 'ℹ️' : '⚠️'}
              </span>
              <p>{feedback.text}</p>
            </div>
            <button
              type="button"
              className="plans-alert__close"
              onClick={() => setFeedback(null)}
              aria-label="إغلاق التنبيه"
            >
              ×
            </button>
          </div>
        )}

        {/* Comparison Grid */}
        <section className="plans-grid" aria-label="مقارنة الباقات">
          {/* Free Plan Card */}
          <article className={`plan-card plan-card--free ${isAuthenticated && !isPremiumActive ? 'plan-card--current' : ''}`}>
            <div className="plan-card__header">
              <div className="plan-card__badge-row">
                <span className="plan-badge plan-badge--free">بداية مجانية</span>
                {isAuthenticated && !isPremiumActive && (
                  <span className="plan-badge plan-badge--active">باقتك الحالية</span>
                )}
              </div>
              <h2 className="plan-card__title">الباقة المجانية</h2>
              <p className="plan-card__desc">
                مناسبة لتجربة مكتبة سوبر قيم واستكشاف القصص المجانية والعينات قبل الاشتراك.
              </p>

              <div className="plan-price">
                <div className="plan-price__main">
                  <span className="plan-price__amount">0</span>
                  <span className="plan-price__currency">ج.م / شهرياً</span>
                </div>
                <span className="plan-price__note">مجانية للأبد بدون بطاقة بنكية</span>
              </div>
            </div>

            <div className="plan-card__divider" />

            <ul className="plan-features">
              {FREE_FEATURES.map((feature, index) => (
                <li key={index} className="plan-features__item">
                  <span className="plan-features__check plan-features__check--free" aria-hidden="true">✓</span>
                  <span>{feature}</span>
                </li>
              ))}
            </ul>

            <div className="plan-card__footer">
              {!isAuthenticated ? (
                <Link to="/signup?redirect=/plans" viewTransition className="btn plan-btn plan-btn--free">
                  أنشئ حساباً مجانياً
                </Link>
              ) : isPremiumActive ? (
                <button
                  type="button"
                  className="btn plan-btn plan-btn--muted"
                  onClick={() => setCancelConfirmOpen(true)}
                >
                  العودة إلى الباقة المجانية
                </button>
              ) : (
                <Link to="/library" viewTransition className="btn plan-btn plan-btn--free">
                  تصفح المكتبة المجانية
                </Link>
              )}
              <p className="plan-card__hint">
                يمكنك في أي وقت شراء أي قصة بشكل منفرد والاحتفاظ بها للأبد.
              </p>
            </div>
          </article>

          {/* SuperKayyem Plus Card */}
          <article className="plan-card plan-card--premium">
            <div className="plan-card__ribbon" aria-hidden="true">
              الأكثر تميزاً — عرض الإطلاق
            </div>

            <div className="plan-card__header">
              <div className="plan-card__badge-row">
                <span className="plan-badge plan-badge--gold">
                  <span aria-hidden="true">👑</span> سوبر قيم بلس
                </span>
                <span className="plan-badge plan-badge--save">وفر 25% خلال فترة الإطلاق</span>
              </div>
              <h2 className="plan-card__title">باقة سوبر قيم بلس</h2>
              <p className="plan-card__desc">
                التجربة الكاملة لأسرتك مع وصول غير محدود لكل القصص الحالية والجديدة وتجربة قراءة ثلاثية الأبعاد كاملة.
              </p>

              <div className="plan-price plan-price--premium">
                <div className="plan-price__discount-row">
                  <span className="plan-price__old">200 ج.م</span>
                  <span className="plan-price__save-pill">خصم الإطلاق 25%</span>
                </div>
                <div className="plan-price__main">
                  <span className="plan-price__amount">149</span>
                  <span className="plan-price__currency">ج.م / شهرياً</span>
                </div>
                <span className="plan-price__note">وفر 25% خلال فترة الإطلاق — إلغاء مرن في أي وقت</span>
              </div>
            </div>

            <div className="plan-card__divider" />

            <ul className="plan-features">
              {PREMIUM_FEATURES.map((feature, index) => (
                <li key={index} className="plan-features__item">
                  <span className="plan-features__check plan-features__check--premium" aria-hidden="true">★</span>
                  <span>{feature}</span>
                </li>
              ))}
            </ul>

            <div className="plan-card__footer">
              {!isAuthenticated ? (
                <button
                  type="button"
                  className="btn plan-btn plan-btn--premium"
                  onClick={() => navigate('/login?redirect=/plans')}
                >
                  سجل دخولك للاشتراك الآن
                </button>
              ) : isPremiumActive ? (
                <div className="plan-active-status">
                  <div className="plan-active-status__header">
                    <span className="plan-active-status__icon" aria-hidden="true">✅</span>
                    <div>
                      <strong>أنت مشترك حالياً في سوبر قيم بلس</strong>
                      <p className="plan-active-status__expiry">
                        صالح حتى: <span>{formatArabicDate(subscriptionExpiresAt)}</span>
                      </p>
                    </div>
                  </div>
                  <div className="plan-active-status__actions">
                    <Link to="/library" viewTransition className="btn plan-btn plan-btn--premium">
                      استكشف جميع القصص المفتوحة
                    </Link>
                    <button
                      type="button"
                      className="btn plan-btn plan-btn--danger-outline"
                      onClick={() => setCancelConfirmOpen(true)}
                    >
                      إلغاء الاشتراك والعودة للخطة المجانية
                    </button>
                  </div>
                </div>
              ) : (
                <button
                  type="button"
                  className="btn plan-btn plan-btn--premium"
                  onClick={() => setCheckoutOpen(true)}
                >
                  اشترك الآن في سوبر قيم بلس (تفعيل فوري تجريبي)
                </button>
              )}

              <p className="plan-card__hint">
                وضع التفعيل التجريبي — جاهز للربط مع بوابة Paymob.
                {isAuthenticated && purchasedStoryIds.length > 0 && (
                  <> لديك حالياً {purchasedStoryIds.length} قصة مشتراة تظل ملكك دائماً حتى بعد الإلغاء.</>
                )}
              </p>
            </div>
          </article>
        </section>

        {/* Assurance Strip */}
        <section className="plans-assurance" aria-label="مميزات الاشتراك">
          <div className="plans-assurance__item">
            <span className="plans-assurance__icon" aria-hidden="true">🛡️</span>
            <div>
              <h3>ملكية دائمة للمشتريات</h3>
              <p>القصص التي تشتريها بشكل منفرد تبقى في حسابك للأبد حتى عند إلغاء الاشتراك.</p>
            </div>
          </div>
          <div className="plans-assurance__item">
            <span className="plans-assurance__icon" aria-hidden="true">👨‍👩‍👧‍👦</span>
            <div>
              <h3>مناسبة لجميع أطفال الأسرة</h3>
              <p>حساب عائلي واحد يدعم ملفات متعددة لأطفالك باختلاف أعمارهم.</p>
            </div>
          </div>
          <div className="plans-assurance__item">
            <span className="plans-assurance__icon" aria-hidden="true">🔄</span>
            <div>
              <h3>حرية الإلغاء في أي وقت</h3>
              <p>لا توجد عقود طويلة أو التزامات خفية؛ تحكم كامل في باقتك بضغطة زر.</p>
            </div>
          </div>
        </section>
      </div>

      {/* Demo Checkout Confirmation Modal */}
      {checkoutOpen && (
        <div
          className="plans-modal-backdrop"
          role="dialog"
          aria-modal="true"
          aria-labelledby="demo-checkout-title"
          onClick={() => !isSubmitting && setCheckoutOpen(false)}
        >
          <div className="plans-modal" onClick={(e) => e.stopPropagation()}>
            <div className="plans-modal__header">
              <div>
                <span className="plan-badge plan-badge--gold mb-2">
                  <span aria-hidden="true">👑</span> تأكيد الاشتراك
                </span>
                <h2 id="demo-checkout-title" className="plans-modal__title">
                  تفعيل باقة سوبر قيم بلس
                </h2>
              </div>
              <button
                type="button"
                className="plans-modal__close"
                onClick={() => !isSubmitting && setCheckoutOpen(false)}
                aria-label="إغلاق نافذة التأكيد"
                disabled={isSubmitting}
              >
                ×
              </button>
            </div>

            <div className="plans-modal__body">
              <div className="plans-summary-box">
                <div className="plans-summary-row">
                  <span>الباقة المختارة</span>
                  <strong>سوبر قيم بلس (شهرية)</strong>
                </div>
                <div className="plans-summary-row">
                  <span>الحساب</span>
                  <strong>{user?.email || user?.firstName || 'حسابك الحالي'}</strong>
                </div>
                <div className="plans-summary-row">
                  <span>السعر الأساسي</span>
                  <span className="plans-summary-old">200 ج.م</span>
                </div>
                <div className="plans-summary-row plans-summary-row--total">
                  <span>الإجمالي بعد خصم الإطلاق (25%)</span>
                  <strong>149 ج.م / شهرياً</strong>
                </div>
              </div>

              <div className="plans-payment-methods">
                <p className="plans-payment-methods__label">طريقة الدفع (معاينة للربط المستقبلي):</p>
                <div className="plans-payment-methods__grid">
                  <button
                    type="button"
                    className={`plans-method-btn ${paymentMethod === 'card' ? 'plans-method-btn--active' : ''}`}
                    onClick={() => setPaymentMethod('card')}
                  >
                    <span aria-hidden="true">💳</span> بطاقة بنكية
                  </button>
                  <button
                    type="button"
                    className={`plans-method-btn ${paymentMethod === 'wallet' ? 'plans-method-btn--active' : ''}`}
                    onClick={() => setPaymentMethod('wallet')}
                  >
                    <span aria-hidden="true">📱</span> محفظة إلكترونية
                  </button>
                </div>
              </div>

              <div className="plans-demo-note">
                <span aria-hidden="true">⚡</span>
                <p>
                  وضع التفعيل التجريبي — جاهز للربط مع بوابة Paymob. لن يتم خصم أي مبالغ حقيقية الآن، وسيتم تفعيل جميع مزايا سوبر قيم بلس لحسابك فوراً لمدة 30 يوماً.
                </p>
              </div>
            </div>

            <div className="plans-modal__footer">
              <button
                type="button"
                className="btn plan-btn plan-btn--premium"
                onClick={handleConfirmDemoCheckout}
                disabled={isSubmitting}
              >
                {isSubmitting ? 'جارٍ تفعيل الاشتراك...' : 'تأكيد وتفعيل الاشتراك فوراً'}
              </button>
              <button
                type="button"
                className="btn plan-btn plan-btn--muted"
                onClick={() => setCheckoutOpen(false)}
                disabled={isSubmitting}
              >
                إلغاء
              </button>
            </div>
          </div>
        </div>
      )}

      {/* Cancel Subscription Confirmation Modal */}
      {cancelConfirmOpen && (
        <div
          className="plans-modal-backdrop"
          role="dialog"
          aria-modal="true"
          aria-labelledby="cancel-sub-title"
          onClick={() => !isSubmitting && setCancelConfirmOpen(false)}
        >
          <div className="plans-modal" onClick={(e) => e.stopPropagation()}>
            <div className="plans-modal__header">
              <div>
                <h2 id="cancel-sub-title" className="plans-modal__title">
                  تأكيد إلغاء الاشتراك
                </h2>
              </div>
              <button
                type="button"
                className="plans-modal__close"
                onClick={() => !isSubmitting && setCancelConfirmOpen(false)}
                aria-label="إغلاق نافذة التأكيد"
                disabled={isSubmitting}
              >
                ×
              </button>
            </div>

            <div className="plans-modal__body">
              <p className="plans-modal__text">
                هل أنت متأكد من رغبتك في إلغاء اشتراكك في <strong>سوبر قيم بلس</strong> والعودة إلى الباقة المجانية؟
              </p>
              <div className="plans-preserve-note">
                <span aria-hidden="true">✅</span>
                <p>
                  ستظل جميع القصص المجانية متاحة لك بالكامل، بالإضافة إلى احتفاظك الدائم بجميع القصص التي قمت بشرائها بشكل منفرد ({purchasedStoryIds.length} قصة).
                </p>
              </div>
            </div>

            <div className="plans-modal__footer">
              <button
                type="button"
                className="btn plan-btn plan-btn--danger"
                onClick={handleConfirmCancel}
                disabled={isSubmitting}
              >
                {isSubmitting ? 'جارٍ الإلغاء...' : 'نعم، إلغاء الاشتراك'}
              </button>
              <button
                type="button"
                className="btn plan-btn plan-btn--muted"
                onClick={() => setCancelConfirmOpen(false)}
                disabled={isSubmitting}
              >
                الاحتفاظ بالاشتراك
              </button>
            </div>
          </div>
        </div>
      )}
    </div>
  );
}

export default PlansPage;
