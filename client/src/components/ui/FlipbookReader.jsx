import { useState, useEffect, useRef, useCallback } from 'react';
import { Link } from 'react-router-dom';
import { useAuth } from '../../context/AuthContext';
import '../../styles/FlipbookReader.css';

const PDFJS_CDN_WORKERS = [
  'https://cdnjs.cloudflare.com/ajax/libs/pdf.js/3.11.174/pdf.worker.min.js',
  'https://cdn.jsdelivr.net/npm/pdfjs-dist@3.11.174/build/pdf.worker.min.js',
];

async function ensurePdfJsLoaded() {
  if (window.pdfjsLib) {
    if (!window.pdfjsLib.GlobalWorkerOptions.workerSrc) {
      window.pdfjsLib.GlobalWorkerOptions.workerSrc = PDFJS_CDN_WORKERS[0];
    }
    return window.pdfjsLib;
  }

  const scripts = [
    {
      src: 'https://cdnjs.cloudflare.com/ajax/libs/pdf.js/3.11.174/pdf.min.js',
      integrity: 'sha384-/1qUCSGwTur9vjf/z9lmu/eCUYbpOTgSjmpbMQZ1/CtX2v/WcAIKqRv+U1DUCG6e',
    },
    {
      src: 'https://cdn.jsdelivr.net/npm/pdfjs-dist@3.11.174/build/pdf.min.js',
      integrity: 'sha384-/1qUCSGwTur9vjf/z9lmu/eCUYbpOTgSjmpbMQZ1/CtX2v/WcAIKqRv+U1DUCG6e',
    },
  ];

  for (let i = 0; i < scripts.length; i++) {
    try {
      await new Promise((resolve, reject) => {
        const s = document.createElement('script');
        s.src = scripts[i].src;
        s.integrity = scripts[i].integrity;
        s.crossOrigin = 'anonymous';
        s.referrerPolicy = 'no-referrer';
        s.onload = resolve;
        s.onerror = reject;
        document.head.appendChild(s);
      });
      if (window.pdfjsLib) {
        window.pdfjsLib.GlobalWorkerOptions.workerSrc = PDFJS_CDN_WORKERS[i] || PDFJS_CDN_WORKERS[0];
        return window.pdfjsLib;
      }
    } catch {
      // Try next CDN
    }
  }
  throw new Error('تعذر تحميل مكتبة قارئ الكتب PDF.js');
}

function playPageFlipSound(audioCtxRef, enabled) {
  if (!enabled) return;
  try {
    const AudioCtx = window.AudioContext || window.webkitAudioContext;
    if (!AudioCtx) return;
    if (!audioCtxRef.current) {
      audioCtxRef.current = new AudioCtx();
    }
    const ctx = audioCtxRef.current;
    if (ctx.state === 'suspended') ctx.resume();

    const duration = 0.2;
    const sampleRate = ctx.sampleRate;
    const bufferSize = Math.floor(sampleRate * duration);
    const buffer = ctx.createBuffer(1, bufferSize, sampleRate);
    const data = buffer.getChannelData(0);
    let b0 = 0, b1 = 0, b2 = 0;

    for (let i = 0; i < bufferSize; i++) {
      const t = i / bufferSize;
      const env = Math.sin(Math.PI * Math.pow(t, 0.72)) * (1 - 0.35 * t);
      const white = Math.random() * 2 - 1;
      b0 = 0.997 * b0 + white * 0.029;
      b1 = 0.985 * b1 + white * 0.032;
      b2 = 0.950 * b2 + white * 0.048;
      data[i] = (b0 + b1 + b2 + white * 0.12) * env * 0.26;
    }

    const noise = ctx.createBufferSource();
    noise.buffer = buffer;
    const filter = ctx.createBiquadFilter();
    filter.type = 'bandpass';
    filter.frequency.setValueAtTime(1100, ctx.currentTime);
    filter.frequency.exponentialRampToValueAtTime(2200, ctx.currentTime + duration * 0.5);
    filter.frequency.exponentialRampToValueAtTime(850, ctx.currentTime + duration);
    filter.Q.value = 1.4;

    const gain = ctx.createGain();
    gain.gain.setValueAtTime(0.16, ctx.currentTime);
    gain.gain.exponentialRampToValueAtTime(0.01, ctx.currentTime + duration);

    noise.connect(filter);
    filter.connect(gain);
    gain.connect(ctx.destination);
    noise.start();
  } catch {
    // Ignore audio errors if blocked by browser autoplay policy
  }
}

function wrapArabicCanvasText(ctx, text, rightX, y, maxWidth, lineHeight) {
  const words = (text || '').split(' ');
  let line = '';
  for (let n = 0; n < words.length; n++) {
    const testLine = line + words[n] + ' ';
    if (ctx.measureText(testLine).width > maxWidth && n > 0) {
      ctx.fillText(line.trim(), rightX, y);
      line = words[n] + ' ';
      y += lineHeight;
    } else {
      line = testLine;
    }
  }
  ctx.fillText(line.trim(), rightX, y);
  return y;
}

function wrapArabicCanvasTextLines(ctx, text, maxWidth) {
  if (!text) return [];
  const paragraphs = text.split(/\r?\n/);
  const lines = [];

  for (const para of paragraphs) {
    if (!para.trim()) {
      continue;
    }
    const words = para.trim().split(/\s+/);
    let currentLine = '';
    for (let n = 0; n < words.length; n++) {
      const testLine = currentLine ? currentLine + ' ' + words[n] : words[n];
      if (ctx.measureText(testLine).width > maxWidth && n > 0) {
        lines.push(currentLine.trim());
        currentLine = words[n];
      } else {
        currentLine = testLine;
      }
    }
    if (currentLine) {
      lines.push(currentLine.trim());
    }
  }
  return lines;
}

function loadImageAsync(url) {
  return new Promise((resolve) => {
    if (!url) return resolve(null);
    const img = new Image();
    img.crossOrigin = 'anonymous';
    img.onload = () => resolve(img);
    img.onerror = () => resolve(null);
    img.src = url;
  });
}

function drawOrnamentalDivider(ctx, y, width) {
  const startX = 140;
  const endX = width - 140;
  const midX = width / 2;

  ctx.strokeStyle = '#d97706';
  ctx.lineWidth = 1.5;

  ctx.beginPath();
  ctx.moveTo(startX, y);
  ctx.lineTo(midX - 16, y);
  ctx.stroke();

  ctx.beginPath();
  ctx.moveTo(midX + 16, y);
  ctx.lineTo(endX, y);
  ctx.stroke();

  // Center diamond
  ctx.save();
  ctx.fillStyle = '#d97706';
  ctx.translate(midX, y);
  ctx.rotate(Math.PI / 4);
  ctx.fillRect(-6, -6, 12, 12);
  ctx.restore();
}

function drawRoundedImage(ctx, img, x, y, w, h, radius) {
  ctx.save();
  ctx.beginPath();
  ctx.moveTo(x + radius, y);
  ctx.lineTo(x + w - radius, y);
  ctx.quadraticCurveTo(x + w, y, x + w, y + radius);
  ctx.lineTo(x + w, y + h - radius);
  ctx.quadraticCurveTo(x + w, y + h, x + w - radius, y + h);
  ctx.lineTo(x + radius, y + h);
  ctx.quadraticCurveTo(x, y + h, x, y + h - radius);
  ctx.lineTo(x, y + radius);
  ctx.quadraticCurveTo(x, y, x + radius, y);
  ctx.closePath();
  ctx.clip();

  // Cover aspect ratio center-cropped
  const imgAspect = img.naturalWidth / img.naturalHeight;
  const targetAspect = w / h;
  let sx = 0, sy = 0, sw = img.naturalWidth, sh = img.naturalHeight;

  if (imgAspect > targetAspect) {
    sw = img.naturalHeight * targetAspect;
    sx = (img.naturalWidth - sw) / 2;
  } else {
    sh = img.naturalWidth / targetAspect;
    sy = (img.naturalHeight - sh) / 2;
  }

  ctx.drawImage(img, sx, sy, sw, sh, x, y, w, h);
  ctx.restore();

  // Frame border
  ctx.save();
  ctx.strokeStyle = '#cbd5e1';
  ctx.lineWidth = 2;
  ctx.beginPath();
  ctx.moveTo(x + radius, y);
  ctx.lineTo(x + w - radius, y);
  ctx.quadraticCurveTo(x + w, y, x + w, y + radius);
  ctx.lineTo(x + w, y + h - radius);
  ctx.quadraticCurveTo(x + w, y + h, x + w - radius, y + h);
  ctx.lineTo(x + radius, y + h);
  ctx.quadraticCurveTo(x, y + h, x, y + h - radius);
  ctx.lineTo(x, y + radius);
  ctx.quadraticCurveTo(x, y, x + radius, y);
  ctx.closePath();
  ctx.stroke();
  ctx.restore();
}

async function renderStoryPagesToCanvases(story) {
  const width = 800;
  const height = 1000;
  const rawPages = Array.isArray(story?.pages) && story.pages.length > 0
    ? story.pages
    : [{ pageNum: 1, content: story?.description || 'محتوى القصة متاح قريباً!' }];

  // Pre-load images asynchronously
  const loadedImages = await Promise.all(
    rawPages.map((p) => {
      const imgUrl = p.illustrationUrl || p.IllustrationUrl;
      return imgUrl ? loadImageAsync(imgUrl) : Promise.resolve(null);
    })
  );

  return rawPages.map((p, idx) => {
    const canvas = document.createElement('canvas');
    canvas.width = width;
    canvas.height = height;
    const ctx = canvas.getContext('2d');

    // Warm cream storybook background
    ctx.fillStyle = '#fdfbf7';
    ctx.fillRect(0, 0, width, height);

    // Decorative frame (Super Kayyem Navy & Gold)
    ctx.strokeStyle = '#1e3a8a';
    ctx.lineWidth = 4;
    ctx.strokeRect(36, 36, width - 72, height - 72);

    ctx.strokeStyle = '#d97706';
    ctx.lineWidth = 2;
    ctx.strokeRect(48, 48, width - 96, height - 96);

    ctx.direction = 'rtl';
    const headline = p.headline || p.Headline;
    const hasSeparator = p.hasSeparator || p.HasSeparator;
    const img = loadedImages[idx];
    const contentText = p.content || p.Content || '';

    let curY = 85;

    // Header: Headline or Story Title
    if (headline) {
      ctx.textAlign = 'center';
      ctx.fillStyle = '#1e3a8a';
      ctx.font = 'bold 30px "Tajawal", "Cairo", sans-serif';
      ctx.fillText(headline, width / 2, curY);
      curY += 25;
    } else {
      ctx.textAlign = 'center';
      ctx.fillStyle = '#1e3a8a';
      ctx.font = 'bold 22px "Tajawal", "Cairo", sans-serif';
      ctx.fillText(story?.title || 'قصة سوبر قيم', width / 2, curY);
      curY += 20;
    }

    // Ornamental Divider
    if (hasSeparator) {
      drawOrnamentalDivider(ctx, curY + 10, width);
      curY += 35;
    } else {
      curY += 15;
    }

    if (img) {
      // Upper half illustration: 360px height (space reserved only when image is uploaded)
      const imgX = 70;
      const imgY = curY + 10;
      const imgW = width - 140; // 660px
      const imgH = 360;

      drawRoundedImage(ctx, img, imgX, imgY, imgW, imgH, 12);

      // Lower half text: font 25px, lineHeight 42px
      const textStartY = imgY + imgH + 50;
      ctx.textAlign = 'right';
      ctx.fillStyle = '#1e293b';
      ctx.font = '500 25px "Tajawal", "Cairo", sans-serif';

      const maxTextWidth = width - 140;
      const lines = wrapArabicCanvasTextLines(ctx, contentText, maxTextWidth);

      let textY = textStartY;
      for (const line of lines) {
        ctx.fillText(line, width - 70, textY);
        textY += 42;
      }
    } else {
      // No illustration: Start directly from the top/start of the page body without reserving space for an image
      const textStartY = curY + 25;
      ctx.textAlign = 'right';
      ctx.fillStyle = '#1e293b';
      ctx.font = '500 28px "Tajawal", "Cairo", sans-serif';

      const maxTextWidth = width - 140;
      const lines = wrapArabicCanvasTextLines(ctx, contentText, maxTextWidth);
      const lineHeight = 48;

      let textY = textStartY;
      for (const line of lines) {
        ctx.fillText(line, width - 70, textY);
        textY += lineHeight;
      }
    }

    // Page number footer
    ctx.textAlign = 'center';
    ctx.fillStyle = '#64748b';
    ctx.font = '700 20px "Tajawal", "Cairo", sans-serif';
    ctx.fillText(`— صفحة ${p.pageNum || p.PageNum || idx + 1} —`, width / 2, height - 60);

    return canvas;
  });
}

const generateCanvasesFromStoryPages = renderStoryPagesToCanvases;

export function FlipbookReader({
  story,
  maxAllowedPages,
  paywallMode = null,
  storyPrice,
  storyId,
  storyTitle,
  onPurchaseStory,
  currentPath,
  isPurchasing = false,
  purchaseError = '',
}) {
  const { token } = useAuth();
  const wrapperRef = useRef(null);
  const stageRef = useRef(null);
  const zoomLayerRef = useRef(null);
  const viewportRef = useRef(null);
  const audioCtxRef = useRef(null);

  const [pageCanvases, setPageCanvases] = useState([]);
  const [pageAspect, setPageAspect] = useState(900 / 1240);
  const [loading, setLoading] = useState(true);
  const [loadingProgress, setLoadingProgress] = useState(10);
  const [loadingText, setLoadingText] = useState('جاري تجهيز صفحات القصة...');

  const [singleMode, setSingleMode] = useState(() => window.innerWidth <= 768);
  const [currentIndex, setCurrentIndex] = useState(0);
  const [turningIndex, setTurningIndex] = useState(null);
  const [bookSize, setBookSize] = useState({ width: 700, height: 480 });

  const [soundEnabled, setSoundEnabled] = useState(true);
  const [isFullscreen, setIsFullscreen] = useState(false);

  // Simple Child-Friendly Zoom & Pan state
  const [zoom, setZoom] = useState(1);
  const [pan, setPan] = useState({ x: 0, y: 0 });
  const [isDraggingPan, setIsDraggingPan] = useState(false);

  // Paywall overlay state
  const [showPaywall, setShowPaywall] = useState(false);
  const [localPurchaseError, setLocalPurchaseError] = useState('');
  const [localPurchasing, setLocalPurchasing] = useState(false);

  // Load PDF from story.pdfUrl (via /api/stories/{id}/pdf proxy or direct URL), fallback to story.pages
  useEffect(() => {
    let cancelled = false;

    async function loadStoryBook() {
      setLoading(true);
      setLoadingProgress(10);
      setCurrentIndex(0);
      setZoom(1);
      setPan({ x: 0, y: 0 });

      const isPaidStory = Number(story?.price ?? 0) > 0;
      const directPdfUrl = !isPaidStory ? (story?.pdfUrl || story?.PdfUrl || '') : '';
      const hasPdf = Boolean(story?.hasPdf || story?.HasPdf || String(directPdfUrl).trim().length > 0);

      if (hasPdf) {
        try {
          setLoadingText('جاري فتح كتاب القصة المصور...');
          const pdfjsLib = await ensurePdfJsLoaded();

          // For paid stories, use only the authorized /api/stories/{id}/pdf endpoint with Bearer token.
          // Direct story.pdfUrl fallback is only permitted for free (price === 0) stories.
          const candidateRequests = [
            story?.id && (token || !isPaidStory)
              ? {
                  url: `/api/stories/${story.id}/pdf`,
                  init: token ? { headers: { Authorization: `Bearer ${token}` } } : undefined,
                }
              : null,
            !isPaidStory && directPdfUrl ? { url: directPdfUrl, init: undefined } : null,
          ].filter(Boolean);

          let pdfDoc = null;
          for (const req of candidateRequests) {
            try {
              const res = await fetch(req.url, req.init);
              if (!res.ok) continue;
              const buf = await res.arrayBuffer();
              pdfDoc = await pdfjsLib.getDocument({ data: buf }).promise;
              if (pdfDoc) break;
            } catch {
              // Try next candidate URL
            }
          }

          if (pdfDoc && pdfDoc.numPages > 0) {
            const total = pdfDoc.numPages;
            const rendered = [];

            for (let pageNum = 1; pageNum <= total; pageNum++) {
              if (cancelled) return;
              setLoadingProgress(Math.round((pageNum / total) * 100));
              setLoadingText(`جاري تحضير صفحة ${pageNum} من ${total}...`);

              const page = await pdfDoc.getPage(pageNum);
              const baseVp = page.getViewport({ scale: 1.0 });
              const scale = Math.min(2.2, Math.max(1.4, 1350 / Math.max(baseVp.width, baseVp.height)));
              const vp = page.getViewport({ scale });

              const canvas = document.createElement('canvas');
              canvas.width = Math.floor(vp.width);
              canvas.height = Math.floor(vp.height);
              const ctx = canvas.getContext('2d', { alpha: false });
              ctx.fillStyle = '#ffffff';
              ctx.fillRect(0, 0, canvas.width, canvas.height);

              await page.render({ canvasContext: ctx, viewport: vp }).promise;
              rendered.push(canvas);

              if (pageNum === 1 && !cancelled) {
                setPageAspect(vp.width / vp.height);
              }
            }

            if (!cancelled) {
              setPageCanvases(rendered);
              setLoading(false);
            }
            return;
          }
        } catch (err) {
          console.warn('PDF load failed, falling back to illustrated text pages:', err);
        }
      }

      // Fallback: Render story.pages onto 3D canvases
      if (!cancelled) {
        const fallbackCanvases = await renderStoryPagesToCanvases(story);
        if (!cancelled && fallbackCanvases && fallbackCanvases.length > 0) {
          setPageAspect(fallbackCanvases[0].width / fallbackCanvases[0].height);
          setPageCanvases(fallbackCanvases);
          setLoading(false);
        }
      }
    }

    loadStoryBook();
    return () => {
      cancelled = true;
    };
  }, [story, token]);

  // Responsive layout calculation (2-page spread on desktop, 1-page on mobile)
  const updateLayoutSize = useCallback(() => {
    const isMobile = window.innerWidth <= 768;
    setSingleMode(isMobile);

    if (!stageRef.current) return;
    const rect = stageRef.current.getBoundingClientRect();
    const availW = Math.max(240, rect.width - (isMobile ? 16 : 64));
    const availH = Math.max(320, rect.height - (isMobile ? 16 : 36));

    const targetRatio = isMobile ? pageAspect : pageAspect * 2;
    let w = availW;
    let h = w / targetRatio;

    if (h > availH) {
      h = availH;
      w = h * targetRatio;
    }

    setBookSize({ width: Math.round(w), height: Math.round(h) });
  }, [pageAspect]);

  useEffect(() => {
    updateLayoutSize(); // eslint-disable-line react-hooks/set-state-in-effect
    window.addEventListener('resize', updateLayoutSize);
    return () => window.removeEventListener('resize', updateLayoutSize);
  }, [updateLayoutSize, isFullscreen]);

  // Calculate maximum index based on mode & 25% sample paywall enforcement
  const totalPages = pageCanvases.length;
  const maxIndex = singleMode
    ? Math.max(0, totalPages - 1)
    : Math.max(0, Math.floor((totalPages - 1) / 2));

  // Resolve effective allowed pages:
  // - Explicit numeric maxAllowedPages > 0 is enforced strictly
  // - maxAllowedPages === null with no paywallMode means full access
  // - paywallMode set without explicit number computes dynamic 25% sample from loaded pages
  const effectiveMaxPages =
    totalPages === 0
      ? null
      : typeof maxAllowedPages === 'number' && maxAllowedPages > 0
      ? Math.min(totalPages, maxAllowedPages)
      : maxAllowedPages === null && !paywallMode
      ? null
      : paywallMode
      ? Math.max(1, Math.ceil(totalPages * 0.25))
      : null;

  const isSampleLimited = effectiveMaxPages != null && effectiveMaxPages < totalPages;
  const activePaywallMode = isSampleLimited ? paywallMode : null;
  const hasPaywallGate = effectiveMaxPages != null && Boolean(paywallMode);

  const allowedMaxIndex = hasPaywallGate
    ? singleMode
      ? Math.min(maxIndex, Math.max(0, effectiveMaxPages - 1))
      : Math.min(maxIndex, Math.max(0, Math.floor((effectiveMaxPages - 1) / 2)))
    : maxIndex;

  // Keep currentIndex within allowed sample bounds when resizing or switching access
  useEffect(() => {
    if (hasPaywallGate && currentIndex > allowedMaxIndex) {
      setCurrentIndex(allowedMaxIndex); // eslint-disable-line react-hooks/set-state-in-effect
    }
  }, [hasPaywallGate, allowedMaxIndex, currentIndex]);

  // Dismiss paywall automatically once access is unlocked (e.g. after login/purchase/subscribe)
  useEffect(() => {
    if (!hasPaywallGate) {
      setShowPaywall(false); // eslint-disable-line react-hooks/set-state-in-effect
      setLocalPurchaseError('');
    }
  }, [hasPaywallGate]);

  // Reset paywall overlay when switching stories
  useEffect(() => {
    setShowPaywall(false); // eslint-disable-line react-hooks/set-state-in-effect
    setLocalPurchaseError('');
  }, [story?.id]);

  const resetZoom = useCallback(() => {
    setZoom(1);
    setPan({ x: 0, y: 0 });
  }, []);

  const handleToggleKidZoom = () => {
    if (showPaywall) return;
    if (zoom > 1.05) {
      resetZoom();
    } else {
      // Zoom smoothly to 1.75x anchored slightly toward the top half for easy reading
      const maxY = Math.max(0, (bookSize.height * 1.75 - bookSize.height) / 2);
      setZoom(1.75);
      setPan({ x: 0, y: maxY * 0.65 });
    }
  };

  const triggerPaywall = useCallback(() => {
    resetZoom();
    setShowPaywall(true);
  }, [resetZoom]);

  const flipNext = useCallback(() => {
    if (showPaywall) return;
    if (hasPaywallGate && currentIndex >= allowedMaxIndex) {
      triggerPaywall();
      return;
    }
    if (currentIndex >= maxIndex) return;

    const target = currentIndex + 1;
    if (hasPaywallGate && target > allowedMaxIndex) {
      triggerPaywall();
      return;
    }
    setTurningIndex(currentIndex);
    setCurrentIndex(target);
    setTimeout(() => setTurningIndex(null), 700);
    playPageFlipSound(audioCtxRef, soundEnabled);
    resetZoom();
  }, [showPaywall, hasPaywallGate, currentIndex, allowedMaxIndex, maxIndex, soundEnabled, resetZoom, triggerPaywall]);

  const flipPrev = useCallback(() => {
    if (showPaywall) {
      setShowPaywall(false);
      return;
    }
    if (currentIndex <= 0) return;
    const target = currentIndex - 1;
    setTurningIndex(target);
    setCurrentIndex(target);
    setTimeout(() => setTurningIndex(null), 700);
    playPageFlipSound(audioCtxRef, soundEnabled);
    resetZoom();
  }, [showPaywall, currentIndex, soundEnabled, resetZoom]);

  // Guarded page-jump helper enforcing sample boundaries
  // eslint-disable-next-line no-unused-vars
  const jumpToPage = useCallback((pageIndex) => {
    const clampedMin = Math.max(0, pageIndex);
    if (hasPaywallGate && clampedMin > allowedMaxIndex) {
      setCurrentIndex(allowedMaxIndex);
      triggerPaywall();
      return;
    }
    setCurrentIndex(Math.min(maxIndex, clampedMin));
    resetZoom();
  }, [hasPaywallGate, allowedMaxIndex, maxIndex, resetZoom, triggerPaywall]);

  // Keyboard arrows support
  useEffect(() => {
    const onKeyDown = (e) => {
      if (e.target && e.target.closest && e.target.closest('input, textarea, select')) {
        return;
      }
      if (e.key === 'ArrowLeft') {
        e.preventDefault();
        flipNext(); // In Arabic RTL, pressing Left advances to the next page
      } else if (e.key === 'ArrowRight') {
        e.preventDefault();
        flipPrev();
      } else if (e.key === 'Escape') {
        if (showPaywall) {
          setShowPaywall(false);
        } else if (zoom > 1.05) {
          resetZoom();
        }
      }
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, [flipNext, flipPrev, zoom, resetZoom, showPaywall]);

  // Fullscreen toggle
  const handleToggleFullscreen = () => {
    if (!wrapperRef.current) return;
    if (!document.fullscreenElement) {
      wrapperRef.current.requestFullscreen?.().catch(() => {});
      setIsFullscreen(true);
    } else {
      document.exitFullscreen?.().catch(() => {});
      setIsFullscreen(false);
    }
  };

  useEffect(() => {
    const onFsChange = () => setIsFullscreen(Boolean(document.fullscreenElement));
    document.addEventListener('fullscreenchange', onFsChange);
    return () => document.removeEventListener('fullscreenchange', onFsChange);
  }, []);

  // Drag-to-pan (when zoomed) or Swipe-to-flip (when not zoomed)
  const gestureRef = useRef({ startX: 0, startY: 0, originPanX: 0, originPanY: 0, active: false });

  const clampPan = (px, py, z) => {
    if (z <= 1.02) return { x: 0, y: 0 };
    const maxX = Math.max(0, (bookSize.width * z - bookSize.width) / 2);
    const maxY = Math.max(0, (bookSize.height * z - bookSize.height) / 2);
    return {
      x: Math.max(-maxX, Math.min(maxX, px)),
      y: Math.max(-maxY, Math.min(maxY, py)),
    };
  };

  const onPointerDown = (e) => {
    if (showPaywall) return;
    if (e.target.closest('button, a, .sk-paywall-overlay')) return;
    const clientX = e.touches ? e.touches[0].clientX : e.clientX;
    const clientY = e.touches ? e.touches[0].clientY : e.clientY;
    gestureRef.current = {
      startX: clientX,
      startY: clientY,
      originPanX: pan.x,
      originPanY: pan.y,
      active: true,
      moved: false,
    };
    if (zoom > 1.05) setIsDraggingPan(true);
  };

  const onPointerMove = (e) => {
    if (!gestureRef.current.active) return;
    const clientX = e.touches ? e.touches[0].clientX : e.clientX;
    const clientY = e.touches ? e.touches[0].clientY : e.clientY;
    const dx = clientX - gestureRef.current.startX;
    const dy = clientY - gestureRef.current.startY;

    if (Math.hypot(dx, dy) > 8) {
      gestureRef.current.moved = true;
    }

    if (zoom > 1.05) {
      const clamped = clampPan(
        gestureRef.current.originPanX + dx,
        gestureRef.current.originPanY + dy,
        zoom
      );
      setPan(clamped);
    }
  };

  const onPointerUp = (e) => {
    if (!gestureRef.current.active) return;
    const clientX = e.changedTouches ? e.changedTouches[0].clientX : e.clientX;
    const dx = clientX - gestureRef.current.startX;

    if (zoom <= 1.05 && gestureRef.current.moved && Math.abs(dx) > 45) {
      // In Arabic RTL: dragging left-to-right (dx > 0) flips page to the right (Next Page)
      if (dx > 45) flipNext();
      else if (dx < -45) flipPrev();
    }

    gestureRef.current.active = false;
    setIsDraggingPan(false);
  };

  // Build leaf descriptor list for rendering (with 1-based page numbers for sample lock masking)
  const leavesData = [];
  if (singleMode) {
    for (let i = 0; i < totalPages; i++) {
      leavesData.push({
        index: i,
        frontCanvas: pageCanvases[i],
        frontPageNum: i + 1,
        backCanvas: null,
        backPageNum: null,
      });
    }
  } else {
    const remaining = Math.max(0, totalPages - 1);
    const numLeaves = Math.ceil(remaining / 2);
    for (let k = 0; k < numLeaves; k++) {
      leavesData.push({
        index: k,
        frontCanvas: pageCanvases[2 * k + 1] || null, // Left side page (Page 2, 4, 6...)
        frontPageNum: 2 * k + 2,
        backCanvas: pageCanvases[2 * k + 2] || null,  // Right side page after flip (Page 3, 5, 7...)
        backPageNum: 2 * k + 3,
      });
    }
  }

  // Page indicator text in friendly Arabic
  let pageLabel = `صفحة ${currentIndex + 1} من ${Math.max(1, totalPages)}`;
  if (!singleMode && totalPages > 1) {
    const rightP = currentIndex * 2 + 1;
    const leftP = currentIndex * 2 + 2;
    const leftAllowed = !hasPaywallGate || leftP <= effectiveMaxPages;
    pageLabel =
      leftP <= totalPages && leftAllowed
        ? `صفحة ${rightP} - ${leftP} من ${totalPages}`
        : `صفحة ${rightP} من ${totalPages}`;
  }

  const resolvedTitle = storyTitle || story?.title || 'قارئ القصص التفاعلي';
  const resolvedId = storyId ?? story?.id;
  const resolvedPrice = Number(storyPrice ?? story?.price ?? 0);
  const formattedPrice = Number.isFinite(resolvedPrice) ? resolvedPrice.toFixed(0) : '0';
  const redirectTarget = currentPath || (resolvedId ? `/story/${resolvedId}` : '/library');
  const encodedRedirect = encodeURIComponent(redirectTarget);
  const buying = isPurchasing || localPurchasing;
  const activeError = purchaseError || localPurchaseError;

  const handleBuyStoryClick = async () => {
    if (!onPurchaseStory || buying) return;
    setLocalPurchaseError('');
    setLocalPurchasing(true);
    try {
      const result = await onPurchaseStory();
      if (result && result.success === false) {
        setLocalPurchaseError(result.error || 'تعذر إتمام شراء القصة حالياً، يرجى المحاولة مرة أخرى.');
      }
    } catch (err) {
      setLocalPurchaseError(err?.message || 'حدث خطأ أثناء إتمام الشراء.');
    } finally {
      setLocalPurchasing(false);
    }
  };

  const atSampleBoundary = hasPaywallGate && currentIndex >= allowedMaxIndex;
  const nextDisabled = !hasPaywallGate && currentIndex >= maxIndex;

  return (
    <div
      ref={wrapperRef}
      dir="rtl"
      className={`sk-flipbook-wrapper${isFullscreen ? ' sk-fullscreen-active' : ''}`}
    >
      {/* Top Child-Friendly Bar */}
      <div className="sk-flipbook-topbar">
        <div className="sk-flipbook-title-group">
          <div className="sk-flipbook-title-badge">
            <span>📖</span>
            <span>{resolvedTitle}</span>
          </div>

          {hasPaywallGate && totalPages > 0 && (
            <span className="sk-sample-badge" role="status">
              <span>🔓</span>
              <span>عينة مجانية: حتى صفحة {effectiveMaxPages} من {totalPages}</span>
            </span>
          )}
        </div>

        <div className="sk-flipbook-tools">
          {/* 1-Tap Child-Friendly Zoom Button */}
          <button
            type="button"
            className={`sk-tool-btn${zoom > 1.05 ? ' zoom-active' : ''}`}
            onClick={handleToggleKidZoom}
            title={zoom > 1.05 ? 'إرجاع حجم الصفحة الطبيعي' : 'تكبير الصفحة لقراءة أوضح'}
          >
            <span>{zoom > 1.05 ? '🔎' : '🔍'}</span>
            <span>{zoom > 1.05 ? 'حجم عادي' : 'تكبير الخط'}</span>
          </button>

          {/* Sound Toggle Button */}
          <button
            type="button"
            className={`sk-tool-btn${soundEnabled ? ' active' : ''}`}
            onClick={() => setSoundEnabled((prev) => !prev)}
            title="تشغيل / كتم صوت تقليب الورق"
          >
            <span>{soundEnabled ? '🔊' : '🔇'}</span>
            <span className="sk-tool-label-hide-mobile">صوت الورق</span>
          </button>

          {/* Fullscreen Button */}
          <button
            type="button"
            className="sk-tool-btn"
            onClick={handleToggleFullscreen}
            title="ملء الشاشة"
          >
            <span>{isFullscreen ? '✕' : '⛶'}</span>
            <span className="sk-tool-label-hide-mobile">
              {isFullscreen ? 'خروج من ملء الشاشة' : 'ملء الشاشة'}
            </span>
          </button>
        </div>
      </div>

      {/* Main 3D Flipbook Stage */}
      <div
        ref={stageRef}
        className="sk-stage-container"
        onMouseDown={onPointerDown}
        onMouseMove={onPointerMove}
        onMouseUp={onPointerUp}
        onTouchStart={onPointerDown}
        onTouchMove={onPointerMove}
        onTouchEnd={onPointerUp}
        onDoubleClick={handleToggleKidZoom}
      >
        {loading && (
          <div className="sk-loading-overlay">
            <div style={{ fontSize: '2.5rem' }}>📚</div>
            <div style={{ fontWeight: 800, fontSize: '1.1rem' }}>{loadingText}</div>
            <div className="sk-progress-bar">
              <div className="sk-progress-fill" style={{ width: `${loadingProgress}%` }} />
            </div>
          </div>
        )}

        <div
          ref={zoomLayerRef}
          className={`sk-book-zoom-layer${isDraggingPan ? ' no-transition' : ''}${
            zoom > 1.05 ? ' is-zoomed' : ''
          }`}
          style={{
            transform: `translate3d(${pan.x}px, ${pan.y}px, 0) scale(${zoom})`,
          }}
        >
          <div
            ref={viewportRef}
            className={`sk-book-viewport${singleMode ? ' single-mode' : ''}`}
            style={{
              width: `${bookSize.width}px`,
              height: `${bookSize.height}px`,
            }}
          >
            <div className="sk-book-hardcover" />
            <div
              className="sk-paper-stack sk-paper-stack-left"
              style={{ width: `${Math.max(2, Math.min(14, (leavesData.length - currentIndex) * 2))}px` }}
            />
            <div
              className="sk-paper-stack sk-paper-stack-right"
              style={{ width: `${Math.max(2, Math.min(14, (currentIndex + 1) * 2))}px` }}
            />
            <div className="sk-book-spine" />

            <div className="sk-leaves-stage">
              {/* Static Right Base Page (Page 1 in 2-Page RTL Spread Mode) */}
              {!singleMode && pageCanvases[0] && (
                <div
                  className="sk-static-base-right"
                  onClick={() => {
                    if (zoom <= 1.05 && !gestureRef.current.moved && currentIndex > 0) {
                      flipPrev();
                    }
                  }}
                >
                  <CanvasFace canvas={pageCanvases[0]} />
                  <div className="sk-gutter-overlay" />
                </div>
              )}

              {/* 3D Flipping Leaves */}
              {leavesData.map((item) => {
                const isFlipped = item.index < currentIndex;
                const isTurning = turningIndex === item.index;
                const total = leavesData.length;
                const zIndex = isTurning
                  ? total + 30
                  : isFlipped
                  ? item.index + 1
                  : total - item.index;

                  const isFrontLocked =
                    hasPaywallGate &&
                    item.frontPageNum != null &&
                    item.frontPageNum > effectiveMaxPages;
                  const isBackLocked =
                    hasPaywallGate &&
                    item.backPageNum != null &&
                    item.backPageNum > effectiveMaxPages;

                return (
                  <div
                    key={item.index}
                    className={`sk-leaf${isFlipped ? ' flipped' : ''}`}
                    style={{ zIndex }}
                    onClick={() => {
                      if (zoom > 1.05 || gestureRef.current.moved || showPaywall) return;
                      if (!isFlipped && item.index === currentIndex) {
                        flipNext();
                      } else if (isFlipped && item.index === currentIndex - 1) {
                        flipPrev();
                      }
                    }}
                  >
                    <div className="sk-leaf-face sk-leaf-front">
                      {isFrontLocked ? (
                        <LockedPageFace
                          pageNum={item.frontPageNum}
                          paywallMode={activePaywallMode || paywallMode}
                          onUnlock={triggerPaywall}
                        />
                      ) : (
                        <CanvasFace canvas={item.frontCanvas} />
                      )}
                      <div className="sk-gutter-overlay" />
                    </div>
                    <div className="sk-leaf-face sk-leaf-back">
                      {isBackLocked ? (
                        <LockedPageFace
                          pageNum={item.backPageNum}
                          paywallMode={activePaywallMode || paywallMode}
                          onUnlock={triggerPaywall}
                        />
                      ) : (
                        <CanvasFace canvas={item.backCanvas} />
                      )}
                      <div className="sk-gutter-overlay" />
                    </div>
                  </div>
                );
              })}
            </div>
          </div>
        </div>

        {/* In-Reader Paywall Overlay (preserves 3D stage layout underneath) */}
        {showPaywall && hasPaywallGate && (
          <div
            className="sk-paywall-overlay"
            role="dialog"
            aria-modal="true"
            aria-labelledby="sk-paywall-title"
          >
            <div className="sk-paywall-card">
              <button
                type="button"
                className="sk-paywall-close"
                onClick={() => setShowPaywall(false)}
                aria-label="العودة إلى صفحات العينة"
              >
                ✕
              </button>

              {paywallMode === 'guest-free' ? (
                <>
                  <div className="sk-paywall-icon">🔐</div>
                  <h3 id="sk-paywall-title" className="sk-paywall-title">
                    انتهت العينة المجانية
                  </h3>
                  <p className="sk-paywall-text">
                    لقد أنهيت العينة المجانية! سجل دخولك مجاناً لاستكمال قراءة القصة كاملة.
                  </p>
                  <div className="sk-paywall-actions">
                    <Link
                      to={`/login?redirect=${encodedRedirect}`}
                      className="sk-paywall-btn sk-paywall-btn--primary"
                    >
                      تسجيل الدخول
                    </Link>
                    <Link
                      to={`/signup?redirect=${encodedRedirect}`}
                      className="sk-paywall-btn sk-paywall-btn--secondary"
                    >
                      إنشاء حساب مجاني
                    </Link>
                  </div>
                </>
              ) : (
                <>
                  <div className="sk-paywall-promo-pill">عرض الإطلاق — وفر 25%</div>
                  <div className="sk-paywall-icon">👑</div>
                  <h3 id="sk-paywall-title" className="sk-paywall-title">
                    افتح القصة كاملة الآن
                  </h3>
                  <p className="sk-paywall-text">
                    لقد قرأت العينة المجانية (حتى صفحة {effectiveMaxPages} من {totalPages}). اختر الطريقة الأنسب لأسرتك لمتابعة القراءة كاملة:
                  </p>

                  {activeError && (
                    <div className="sk-paywall-error" role="alert">
                      {activeError}
                    </div>
                  )}

                  <div className="sk-paywall-actions">
                    <Link
                      to="/plans"
                      className="sk-paywall-btn sk-paywall-btn--premium"
                    >
                      اشترك في سوبر قيم بلس (149 ج.م/شهرياً) لفتح كل القصص
                    </Link>
                    <button
                      type="button"
                      className="sk-paywall-btn sk-paywall-btn--secondary"
                      onClick={handleBuyStoryClick}
                      disabled={buying}
                    >
                      {buying
                        ? 'جاري إتمام الشراء...'
                        : `شراء هذه القصة فقط (${formattedPrice} ج.م)`}
                    </button>
                  </div>
                </>
              )}

              <button
                type="button"
                className="sk-paywall-back-link"
                onClick={() => setShowPaywall(false)}
              >
                ← العودة لتصفح صفحات العينة
              </button>
            </div>
          </div>
        )}
      </div>

      {/* Bottom Kid-Friendly Navigation Controls */}
      <div className="sk-flipbook-bottombar">
        <button
          type="button"
          className="sk-nav-btn"
          disabled={currentIndex <= 0 && !showPaywall}
          onClick={flipPrev}
          aria-label="الصفحة السابقة"
        >
          <span>➡️</span>
          <span>السابق</span>
        </button>

        <div className="sk-page-pill-group">
          <div className="sk-page-pill">{pageLabel}</div>
          {hasPaywallGate && totalPages > 0 && (
            <span className="sk-sample-footer-note">
              عينة حتى ص {effectiveMaxPages}
            </span>
          )}
        </div>

        <button
          type="button"
          className={`sk-nav-btn${atSampleBoundary ? ' sk-nav-btn--locked' : ''}`}
          disabled={nextDisabled}
          onClick={flipNext}
          aria-label={atSampleBoundary ? 'افتح باقي صفحات القصة' : 'الصفحة التالية'}
        >
          <span>{atSampleBoundary ? 'متابعة القراءة' : 'التالي'}</span>
          <span>{atSampleBoundary ? '🔒' : '⬅️'}</span>
        </button>
      </div>
    </div>
  );
}

function LockedPageFace({ pageNum, paywallMode, onUnlock }) {
  return (
    <div className="sk-locked-page">
      <div className="sk-locked-page__icon">{paywallMode === 'guest-free' ? '🔐' : '👑'}</div>
      <div className="sk-locked-page__title">نهاية العينة المجانية</div>
      <p className="sk-locked-page__desc">
        {paywallMode === 'guest-free'
          ? 'سجل دخولك مجاناً لمتابعة القراءة'
          : 'اشترك في بلس أو اشترِ القصة لفتح باقي الصفحات'}
      </p>
      <button
        type="button"
        className="sk-locked-page__btn"
        onClick={(e) => {
          e.stopPropagation();
          onUnlock?.();
        }}
      >
        {paywallMode === 'guest-free' ? 'تسجيل الدخول مجاناً' : 'فتح القصة كاملة'}
      </button>
      {pageNum != null && (
        <span className="sk-locked-page__num">صفحة {pageNum}</span>
      )}
    </div>
  );
}

function CanvasFace({ canvas }) {
  const containerRef = useRef(null);

  useEffect(() => {
    const el = containerRef.current;
    if (!el) return;
    el.innerHTML = '';
    if (canvas) {
      const clone = document.createElement('canvas');
      clone.width = canvas.width;
      clone.height = canvas.height;
      clone.getContext('2d').drawImage(canvas, 0, 0);
      el.appendChild(clone);
    }
  }, [canvas]);

  if (!canvas) {
    return (
      <div className="sk-endpaper">
        <span style={{ fontSize: '2.2rem' }}>🌟</span>
        <span>نهاية القصة — أحسنت القراءة!</span>
      </div>
    );
  }

  return <div ref={containerRef} className="sk-page-canvas-wrap" />;
}

export default FlipbookReader;
