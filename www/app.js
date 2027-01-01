// 中文電子書閱覽器 現代版 — Core Frontend Controller

(() => {
  'use strict';

  // ==================== HOST RPC BRIDGE ====================
  const hasWebView = !!(window.chrome && window.chrome.webview);
  const pendingCalls = new Map();
  let reqSeq = 1;

  if (hasWebView) {
    window.chrome.webview.addEventListener('message', (ev) => {
      const msg = typeof ev.data === 'string' ? JSON.parse(ev.data) : ev.data;
      if (!msg || !msg.requestId) return;
      const entry = pendingCalls.get(msg.requestId);
      if (!entry) return;
      pendingCalls.delete(msg.requestId);
      if (msg.ok) entry.resolve(msg.data);
      else entry.reject(new Error(msg.error || '執行失敗'));
    });
  }

  function hostCall(action, payload = {}) {
    if (!hasWebView) {
      return Promise.reject(new Error('非桌面環境'));
    }
    return new Promise((resolve, reject) => {
      const requestId = `r_${reqSeq++}`;
      pendingCalls.set(requestId, { resolve, reject });
      window.chrome.webview.postMessage({ requestId, action, payload });
    });
  }

  function hostCallWithFiles(action, payload, files) {
    if (!hasWebView || !window.chrome.webview.postMessageWithAdditionalObjects) {
      return Promise.reject(new Error('不支援拖曳原生檔案'));
    }
    return new Promise((resolve, reject) => {
      const requestId = `r_${reqSeq++}`;
      pendingCalls.set(requestId, { resolve, reject });
      window.chrome.webview.postMessageWithAdditionalObjects({ requestId, action, payload }, files);
    });
  }

  // ==================== DEFAULT SETTINGS & PRESETS ====================
  const COLOR_PRESETS = [
    { id: 'xuan', nameKey: 'presetXuan', bg: '#F7F2E7', text: '#2B241D', dark: false },
    { id: 'parchment', nameKey: 'presetParchment', bg: '#EFE4CC', text: '#34281D', dark: false },
    { id: 'sage', nameKey: 'presetSage', bg: '#E3EDCD', text: '#243022', dark: false },
    { id: 'bamboo', nameKey: 'presetBamboo', bg: '#E4EFEF', text: '#1F2F33', dark: false },
    { id: 'inknight', nameKey: 'presetInknight', bg: '#1F2125', text: '#D6D0C4', dark: true },
    { id: 'oled', nameKey: 'presetOled', bg: '#121316', text: '#C5BEB2', dark: true }
  ];

  const t = (key, vars) => (window.I18N ? window.I18N.t(key, vars) : key);

  const DEFAULT_SETTINGS = {
    language: 'zh-TW',
    fontFamily: 'DFKai-SB',
    fontSize: 22,
    textColor: '#2B241D',
    charSpacing: 1,
    lineHeight: 1.75,
    bold: false,
    italic: false,
    antialias: true,
    shadowDir: 'none',
    shadowColor: '#D6C7B2',
    strokeWidth: 0,
    strokeColor: '#FFFFFF',

    direction: 'vertical', // 'vertical' | 'horizontal'
    spreadMode: 'double',  // 'double' | 'single'
    padX: 44,
    padY: 40,
    bgType: 'image',       // 'image' | 'color'
    bgImageUrl: '',        // filled on init to first paper texture if available
    bgColor: '#F7F2E7',
    bgMode: 'tile',        // 'tile' | 'cover' | 'stretch'
    bgSoften: 15,          // 0..85
    chromeDark: false,
    spineGradient: true,
    pageBorder: true,
    showPageNum: true,
    randomBg: false,

    flipAnim: 'bookflip',
    animSpeed: 420,
    autoFlipSec: 12,

    clickFlip: true,
    wheelFlip: true,
    rememberPos: true,
    autoReflow: true,
    autoConvert: true,
    useTwPhrases: true,
    sidebarOpen: true,
    sidebarPanel: 'chapters',
    settingsVersion: 2
  };

  // ==================== APP STATE ====================
  let settings = { ...DEFAULT_SETTINGS };
  let readingState = {
    positions: {},   // bookId -> { charOffset, percent, updatedAt }
    bookmarks: {},   // bookId -> [{ id, charOffset, label, pageHint, createdAt }]
    recent: []       // [{ path, title, format, isUrl, percent, openedAt }]
  };

  let backgrounds = [];
  let systemFonts = [];
  let currentFolder = '';
  let currentParentFolder = null;

  // Multi-tab open books: [{ id, book, encoding, reflow, convertMode, appliedConvert, layout, spreadIndex, charOffset, searchQuery }]
  let openTabs = [];
  let activeTabIndex = -1;

  let isFullscreen = false;
  let autoFlipTimer = null;
  let autoFlipCountdown = 0;
  let resizeTimer = null;
  let toastTimer = null;
  let wheelLockUntil = 0;

  const paginator = new window.BookPaginator();
  let animator = null;

  // ==================== DOM SHORTCUTS ====================
  const $ = (id) => document.getElementById(id);

  const els = {
    topChrome: $('topChrome'),
    statusBar: $('statusBar'),
    bookTabs: $('bookTabs'),
    sidebar: $('sidebar'),
    welcomeView: $('welcomeView'),
    bookViewport: $('bookViewport'),
    bookFrame: $('bookFrame'),
    bookSurface: $('bookSurface'),
    bgLayer: $('bgLayer'),
    bgOpacityMask: $('bgOpacityMask'),
    spineGradient: $('spineGradient'),
    spreadContainer: $('spreadContainer'),
    slotLeft: $('slotLeft'),
    slotRight: $('slotRight'),
    pageContentLeft: $('pageContentLeft'),
    pageContentRight: $('pageContentRight'),
    pageFooterLeft: $('pageFooterLeft'),
    pageFooterRight: $('pageFooterRight'),
    animOverlay: $('animOverlay'),
    dropOverlay: $('dropOverlay'),

    btnDirection: $('btnDirection'),
    lblDirection: $('lblDirection'),
    btnSpreadMode: $('btnSpreadMode'),
    lblSpreadMode: $('lblSpreadMode'),
    selQuickFont: $('selQuickFont'),
    lblFontSize: $('lblFontSize'),
    btnBold: $('btnBold'),
    btnItalic: $('btnItalic'),
    selConvert: $('selConvert'),
    selEncoding: $('selEncoding'),
    btnReflow: $('btnReflow'),
    btnAutoFlip: $('btnAutoFlip'),
    lblAutoFlip: $('lblAutoFlip'),
    btnToggleSidebar: $('btnToggleSidebar'),
    selQuickLang: $('selQuickLang'),

    chapterCountLabel: $('chapterCountLabel'),
    chapterList: $('chapterList'),
    selDrive: $('selDrive'),
    inpDirPath: $('inpDirPath'),
    selFileFilter: $('selFileFilter'),
    fileList: $('fileList'),
    inpSearch: $('inpSearch'),
    searchStatus: $('searchStatus'),
    searchResults: $('searchResults'),
    bookmarkList: $('bookmarkList'),

    recentSection: $('recentSection'),
    recentGrid: $('recentGrid'),

    statusChapter: $('statusChapter'),
    statusMeta: $('statusMeta'),
    statusConvertBadge: $('statusConvertBadge'),
    statusAutoFlip: $('statusAutoFlip'),
    pageSlider: $('pageSlider'),
    statusPageInfo: $('statusPageInfo'),
    statusPercent: $('statusPercent'),

    bgPopover: $('bgPopover'),
    colorPresets: $('colorPresets'),
    bgGrid: $('bgGrid'),
    chkRandomBg: $('chkRandomBg'),
    chkSpineGradient: $('chkSpineGradient'),

    settingsModal: $('settingsModal'),
    urlModal: $('urlModal'),
    jumpModal: $('jumpModal'),
    contextMenu: $('contextMenu'),
    toast: $('toast')
  };

  // ==================== HELPERS ====================
  function showToast(msg, ms = 2400) {
    els.toast.textContent = msg;
    els.toast.classList.remove('hidden');
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => els.toast.classList.add('hidden'), ms);
  }

  function getActiveTab() {
    if (activeTabIndex < 0 || activeTabIndex >= openTabs.length) return null;
    return openTabs[activeTabIndex];
  }

  function persistSettings() {
    if (hasWebView) {
      hostCall('saveSettings', settings).catch(() => {});
    } else {
      try { localStorage.setItem('mbr_settings', JSON.stringify(settings)); } catch (_) {}
    }
  }

  function persistReadingState() {
    if (hasWebView) {
      hostCall('saveReadingState', readingState).catch(() => {});
    } else {
      try { localStorage.setItem('mbr_state', JSON.stringify(readingState)); } catch (_) {}
    }
  }

  function escapeHtml(s) {
    return s
      .replace(/&/g, '&amp;')
      .replace(/</g, '&lt;')
      .replace(/>/g, '&gt;')
      .replace(/"/g, '&quot;');
  }

  function formatFileSize(bytes) {
    if (bytes < 1024) return `${bytes} B`;
    if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
    return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
  }

  // ==================== INITIALIZATION ====================
  async function init() {
    animator = new window.PageFlipAnimator(els.animOverlay, els.bookSurface, els.spreadContainer);
    bindEvents();

    if (hasWebView) {
      try {
        const data = await hostCall('init');
        backgrounds = data.backgrounds || [];
        systemFonts = data.fonts || [];
        if (data.settings && typeof data.settings === 'object' && Object.keys(data.settings).length > 0) {
          settings = { ...DEFAULT_SETTINGS, ...data.settings };
          if (!data.settings.settingsVersion || data.settings.settingsVersion < 2) {
            settings.autoReflow = true;
            settings.settingsVersion = 2;
            persistSettings();
          }
          // If upgrading from older settings without saved language, auto-detect OS locale once
          if (!data.settings.language && window.I18N) {
            settings.language = window.I18N.detectBestLocale(data.systemLocale);
          }
        } else {
          // Brand-new first launch: auto-detect OS language & match natural reading direction!
          if (window.I18N) {
            const detected = window.I18N.detectBestLocale(data.systemLocale);
            settings.language = detected;
            settings.direction = window.I18N.defaultDirectionForLocale(detected);
            // Only auto-convert Simplified -> Taiwan Traditional by default for zh-TW users
            settings.autoConvert = (detected === 'zh-TW');
          }
          const paperBg = backgrounds.find(b => b.name.includes('宣紙') || b.name.includes('信紙')) || backgrounds[0];
          if (paperBg) {
            settings.bgType = 'image';
            settings.bgImageUrl = paperBg.url;
            settings.bgSoften = 10;
          } else {
            settings.bgType = 'color';
          }
        }

        if (data.readingState && typeof data.readingState === 'object') {
          readingState = {
            positions: data.readingState.positions || {},
            bookmarks: data.readingState.bookmarks || {},
            recent: Array.isArray(data.readingState.recent) ? data.readingState.recent : []
          };
        }

        $('lblPhraseCount').textContent = String(data.phraseCount || 0);
        const aboutPhraseEl = $('lblAboutPhraseCount');
        if (aboutPhraseEl) aboutPhraseEl.textContent = Number(data.phraseCount || 0).toLocaleString();
        if (data.hasLegacyHelp) {
          $('btnOpenLegacyHelpSide')?.classList.remove('hidden');
          $('legacyHelpModalWrap')?.classList.remove('hidden');
        }
        await applyLanguage(settings.language || 'zh-TW', false);
        populateFontSelectors();
        populateDriveSelector(data.drives || []);
        populateBackgroundPopover();
        applyAllVisualSettings();
        renderRecentBooks();

        currentFolder = data.defaultFolder || '';
        loadFolder(currentFolder);

        // Open startup command-line files if any
        if (Array.isArray(data.startupFiles) && data.startupFiles.length > 0) {
          for (const f of data.startupFiles) {
            await openLocalFile(f);
          }
        }
      } catch (err) {
        showToast(`初始化錯誤：${err.message}`, 4000);
      }
    } else {
      // Browser preview fallback
      systemFonts = [
        { family: 'DFKai-SB', displayName: '標楷體 (DFKai-SB)', isPreferred: true },
        { family: 'Microsoft JhengHei', displayName: '微軟正黑體 (Microsoft JhengHei)', isPreferred: true },
        { family: 'PMingLiU', displayName: '新細明體 (PMingLiU)', isPreferred: true },
        { family: 'Noto Serif TC', displayName: '思源宋體 (Noto Serif TC)', isPreferred: true }
      ];
      settings.bgType = 'color';
      await applyLanguage(settings.language || 'zh-TW', false);
      populateFontSelectors();
      populateBackgroundPopover();
      applyAllVisualSettings();
      renderRecentBooks();
    }
  }

  async function applyLanguage(langCode, persist = true) {
    settings.language = langCode || 'zh-TW';
    if (window.I18N) {
      await window.I18N.setLanguage(settings.language);
    }
    if (els.selQuickLang) els.selQuickLang.value = settings.language;
    const optLang = $('optLanguage');
    if (optLang) optLang.value = settings.language;

    // Update dynamic UI text that depends on current state
    populateBackgroundPopover();
    applyAllVisualSettings();
    renderChapters();
    renderBookmarks();
    updateStatusBar();

    const tab = getActiveTab();
    const appTitle = t('appTitle');
    if (hasWebView) {
      hostCall('setWindowTitle', { title: tab ? `${tab.book.title} — ${appTitle}` : appTitle }).catch(() => {});
    }
    if (persist) persistSettings();
  }

  function populateFontSelectors() {
    const selects = [els.selQuickFont, $('optFontFamily')];
    for (const sel of selects) {
      sel.innerHTML = '';
      for (const f of systemFonts) {
        const opt = document.createElement('option');
        opt.value = f.family;
        opt.textContent = f.displayName;
        sel.appendChild(opt);
      }
      // Ensure current setting exists
      if (!systemFonts.some(f => f.family === settings.fontFamily) && systemFonts.length > 0) {
        settings.fontFamily = systemFonts[0].family;
      }
      sel.value = settings.fontFamily;
    }
  }

  function populateDriveSelector(drives) {
    els.selDrive.innerHTML = '';
    for (const d of drives) {
      const opt = document.createElement('option');
      opt.value = d.name;
      opt.textContent = d.label;
      els.selDrive.appendChild(opt);
    }
  }

  function populateBackgroundPopover() {
    // Solid color presets
    els.colorPresets.innerHTML = '';
    for (const p of COLOR_PRESETS) {
      const btn = document.createElement('button');
      btn.className = 'color-preset-btn';
      if (settings.bgType === 'color' && settings.bgColor.toLowerCase() === p.bg.toLowerCase()) {
        btn.classList.add('active');
      }
      btn.innerHTML = `<span class="color-swatch" style="background:${p.bg}"></span><span>${escapeHtml(t(p.nameKey))}</span>`;
      btn.addEventListener('click', () => {
        settings.bgType = 'color';
        settings.bgColor = p.bg;
        settings.textColor = p.text;
        settings.chromeDark = p.dark;
        settings.randomBg = false;
        applyAllVisualSettings();
        populateBackgroundPopover();
        persistSettings();
      });
      els.colorPresets.appendChild(btn);
    }

    // Texture backgrounds from Background/ folder
    els.bgGrid.innerHTML = '';
    if (backgrounds.length === 0) {
      els.bgGrid.innerHTML = '<div class="help-note" style="grid-column:1/-1">尚無材質圖片，可點右上角開啟資料夾放入圖片。</div>';
    } else {
      for (const bg of backgrounds) {
        const card = document.createElement('button');
        card.className = 'bg-thumb';
        if (settings.bgType === 'image' && settings.bgImageUrl === bg.url) {
          card.classList.add('active');
        }
        card.innerHTML = `
          <div class="bg-thumb-img" style="background-image:url('${bg.url}')"></div>
          <span class="bg-thumb-name" title="${escapeHtml(bg.name)}">${escapeHtml(bg.name)}</span>
        `;
        card.addEventListener('click', () => {
          settings.bgType = 'image';
          settings.bgImageUrl = bg.url;
          if (settings.chromeDark) {
            settings.chromeDark = false;
            settings.textColor = '#2B241D';
          }
          applyAllVisualSettings();
          populateBackgroundPopover();
          persistSettings();
        });
        els.bgGrid.appendChild(card);
      }
    }

    els.chkRandomBg.checked = settings.randomBg;
    els.chkSpineGradient.checked = settings.spineGradient;
  }

  // ==================== VISUAL STYLING APPLICATION ====================
  function computeTextShadow() {
    const c = settings.shadowColor || '#D6C7B2';
    switch (settings.shadowDir) {
      case 'br': return `2px 2px 2px ${c}`;
      case 'bl': return `-2px 2px 2px ${c}`;
      case 'tr': return `2px -2px 2px ${c}`;
      case 'tl': return `-2px -2px 2px ${c}`;
      case 'glow': return `0 0 3px ${c}, 0 0 6px ${c}`;
      default: return 'none';
    }
  }

  function applyAllVisualSettings() {
    // Chrome theme
    document.body.classList.toggle('chrome-dark', !!settings.chromeDark);
    document.body.classList.toggle('chrome-warm', !settings.chromeDark);
    document.body.classList.toggle('no-antialias', !settings.antialias);

    // Sidebar state
    els.sidebar.classList.toggle('collapsed', !settings.sidebarOpen);
    els.btnToggleSidebar.classList.toggle('active', settings.sidebarOpen);

    // Toolbar indicators
    const isVert = settings.direction === 'vertical';
    const isRtl = settings.direction === 'horizontal-rtl';
    els.lblDirection.textContent = isVert
      ? t('tbDirVertical')
      : (isRtl ? t('tbDirRtl') : t('tbDirHorizontal'));
    els.btnDirection.classList.toggle('active-accent', isVert || isRtl);

    const isDouble = settings.spreadMode === 'double';
    els.lblSpreadMode.textContent = isDouble ? t('tbSpreadDouble') : t('tbSpreadSingle');
    els.bookFrame.classList.toggle('single-mode', !isDouble);
    els.lblAutoFlip.textContent = autoFlipTimer ? t('tbStopAutoFlip') : t('tbAutoFlip');

    els.selQuickFont.value = settings.fontFamily;
    els.lblFontSize.textContent = String(settings.fontSize);
    els.btnBold.classList.toggle('active', settings.bold);
    els.btnItalic.classList.toggle('active', settings.italic);

    // Book surface appearance
    els.bookSurface.classList.toggle('show-page-border', settings.pageBorder);
    els.bookSurface.classList.toggle('hide-page-num', !settings.showPageNum);
    els.spineGradient.style.display = (settings.spineGradient && isDouble) ? 'block' : 'none';

    applyBackgroundLayer(settings.bgType === 'image' ? settings.bgImageUrl : null);

    // Apply typography CSS styles to both page content slots
    const textShadow = computeTextShadow();
    const strokeW = Number(settings.strokeWidth) || 0;
    const strokeStyle = strokeW > 0 ? `${strokeW}px ${settings.strokeColor}` : '0px transparent';

    for (const contentEl of [els.pageContentLeft, els.pageContentRight]) {
      contentEl.style.fontFamily = `"${settings.fontFamily}", "DFKai-SB", "Microsoft JhengHei", serif`;
      contentEl.style.fontSize = `${settings.fontSize}px`;
      contentEl.style.color = settings.textColor;
      contentEl.style.fontWeight = settings.bold ? '700' : '400';
      contentEl.style.fontStyle = settings.italic ? 'italic' : 'normal';
      contentEl.style.letterSpacing = `${settings.charSpacing}px`;
      contentEl.style.textShadow = textShadow;
      contentEl.style.webkitTextStroke = strokeStyle;
      contentEl.style.padding = `${settings.padY}px ${settings.padX}px`;
    }
    for (const foot of [els.pageFooterLeft, els.pageFooterRight]) {
      foot.style.color = settings.textColor;
    }

    syncSettingsModalInputs();
  }

  function applyBackgroundLayer(imageUrl) {
    if (settings.bgType === 'image' && imageUrl) {
      els.bookSurface.style.backgroundColor = '#F7F2E7';
      els.bgLayer.style.backgroundImage = `url('${imageUrl}')`;
      if (settings.bgMode === 'tile') {
        els.bgLayer.style.backgroundRepeat = 'repeat';
        els.bgLayer.style.backgroundSize = 'auto';
        els.bgLayer.style.backgroundPosition = 'top left';
      } else if (settings.bgMode === 'cover') {
        els.bgLayer.style.backgroundRepeat = 'no-repeat';
        els.bgLayer.style.backgroundSize = 'cover';
        els.bgLayer.style.backgroundPosition = 'center';
      } else {
        els.bgLayer.style.backgroundRepeat = 'no-repeat';
        els.bgLayer.style.backgroundSize = '100% 100%';
        els.bgLayer.style.backgroundPosition = 'center';
      }
      els.bgOpacityMask.style.backgroundColor = '#FAF6EE';
      els.bgOpacityMask.style.opacity = String((settings.bgSoften || 0) / 100);
    } else {
      els.bookSurface.style.backgroundColor = settings.bgColor;
      els.bgLayer.style.backgroundImage = 'none';
      els.bgOpacityMask.style.opacity = '0';
    }
  }

  function syncSettingsModalInputs() {
    $('optFontFamily').value = settings.fontFamily;
    $('optFontSize').value = settings.fontSize;
    $('valFontSize').textContent = settings.fontSize;
    $('optTextColor').value = settings.textColor;
    $('optCharSpacing').value = settings.charSpacing;
    $('valCharSpacing').textContent = settings.charSpacing;
    $('optLineHeight').value = settings.lineHeight;
    $('valLineHeight').textContent = Number(settings.lineHeight).toFixed(2);
    $('optBold').checked = settings.bold;
    $('optItalic').checked = settings.italic;
    $('optAntialias').checked = settings.antialias;
    $('optShadowDir').value = settings.shadowDir;
    $('optShadowColor').value = settings.shadowColor;
    $('optStrokeWidth').value = String(settings.strokeWidth);
    $('optStrokeColor').value = settings.strokeColor;

    $('optDirection').value = settings.direction;
    $('optSpreadMode').value = settings.spreadMode;
    $('optPadY').value = settings.padY;
    $('valPadY').textContent = settings.padY;
    $('optPadX').value = settings.padX;
    $('valPadX').textContent = settings.padX;
    $('optBgMode').value = settings.bgMode;
    $('optBgSoften').value = settings.bgSoften;
    $('valBgSoften').textContent = settings.bgSoften;
    $('optBgColor').value = settings.bgColor;
    $('optSpineGradient').checked = settings.spineGradient;
    $('optPageBorder').checked = settings.pageBorder;
    $('optShowPageNum').checked = settings.showPageNum;
    $('optRandomBg').checked = settings.randomBg;

    $('optFlipAnim').value = settings.flipAnim;
    $('optAnimSpeed').value = settings.animSpeed;
    $('valAnimSpeed').textContent = settings.animSpeed;
    $('optAutoFlipSec').value = settings.autoFlipSec;
    $('valAutoFlipSec').textContent = settings.autoFlipSec;

    $('optClickFlip').checked = settings.clickFlip;
    $('optWheelFlip').checked = settings.wheelFlip;
    $('optRememberPos').checked = settings.rememberPos;
    $('optAutoReflow').checked = settings.autoReflow;
    $('optAutoConvert').checked = settings.autoConvert;
    $('optTwPhrases').checked = settings.useTwPhrases;
    if ($('optLanguage')) $('optLanguage').value = settings.language || 'zh-TW';
    if (els.selQuickLang) els.selQuickLang.value = settings.language || 'zh-TW';
  }

  // ==================== BOOK LOADING & TABS ====================
  async function openLocalFile(path, opts = {}) {
    if (!path) return;
    // If already open in a tab and not forcing reload, switch to it
    const existingIdx = openTabs.findIndex(t => !t.book.isUrl && t.book.sourcePath.toLowerCase() === path.toLowerCase());
    if (existingIdx >= 0 && !opts.reload) {
      activateTab(existingIdx);
      return;
    }

    showToast(t('toastLoading'), 1500);
    try {
      const encoding = opts.encoding || 'auto';
      const reflow = opts.reflow !== undefined ? opts.reflow : settings.autoReflow;
      const explicitConvert = opts.convertMode !== undefined;
      const convertMode = explicitConvert ? opts.convertMode : 'none';
      const res = await hostCall('loadBook', {
        path,
        encoding,
        reflow,
        convertMode,
        autoConvertS2T: !explicitConvert && settings.autoConvert,
        useTwPhrases: settings.useTwPhrases
      });

      const savedPos = settings.rememberPos ? readingState.positions[res.book.id] : null;
      const tab = {
        id: res.book.id,
        book: res.book,
        encoding,
        reflow,
        convertMode: res.appliedConvert || 'none',
        layout: null,
        pageIndex: 0,
        charOffset: opts.preserveCharOffset !== undefined ? opts.preserveCharOffset : (savedPos ? savedPos.charOffset : 0),
        searchQuery: ''
      };

      if (existingIdx >= 0) {
        openTabs[existingIdx] = tab;
        activateTab(existingIdx);
      } else {
        openTabs.push(tab);
        activateTab(openTabs.length - 1);
      }

      addRecentBook(res.book, savedPos ? savedPos.percent : 0);
      showToast(t('toastOpened', { title: res.book.title, enc: res.book.detectedEncoding }));
    } catch (err) {
      showToast(`無法開啟檔案：${err.message}`, 4000);
    }
  }

  async function openUrlBook(url, opts = {}) {
    if (!url || !url.trim()) return;
    showToast('正在下載網頁文章…', 2500);
    try {
      const encoding = opts.encoding || 'auto';
      const explicitConvert = opts.convertMode !== undefined;
      const convertMode = explicitConvert ? opts.convertMode : 'none';
      const res = await hostCall('loadUrl', {
        url: url.trim(),
        encoding,
        convertMode,
        autoConvertS2T: !explicitConvert && settings.autoConvert,
        useTwPhrases: settings.useTwPhrases
      });

      const tab = {
        id: res.book.id,
        book: res.book,
        encoding,
        reflow: false,
        convertMode: res.appliedConvert || 'none',
        layout: null,
        pageIndex: 0,
        charOffset: opts.preserveCharOffset || 0,
        searchQuery: ''
      };

      const existingIdx = openTabs.findIndex(t => t.id === tab.id);
      if (existingIdx >= 0) {
        openTabs[existingIdx] = tab;
        activateTab(existingIdx);
      } else {
        openTabs.push(tab);
        activateTab(openTabs.length - 1);
      }
      addRecentBook(res.book, 0);
      showToast(`已載入網頁《${res.book.title}》`);
    } catch (err) {
      showToast(`網頁載入失敗：${err.message}`, 4000);
    }
  }

  function openDemoBook() {
    const demoId = 'builtin://demo-classic';
    const existingIdx = openTabs.findIndex(t => t.id === demoId);
    if (existingIdx >= 0) {
      activateTab(existingIdx);
      return;
    }

    const demoBook = {
      id: demoId,
      title: '鶯韻試讀本・古典文選',
      author: '鶯韻・中文電子書閱覽器 (YingYun)',
      sourcePath: demoId,
      isUrl: false,
      format: 'demo',
      detectedEncoding: 'UTF-8',
      isLikelySimplified: false,
      blocks: [
        { type: 'heading', text: '第一章 蘭亭集序・王羲之', level: 1 },
        { type: 'paragraph', text: '永和九年，歲在癸丑，暮春之初，會於會稽山陰之蘭亭，修禊事也。群賢畢至，少長咸集。此地有崇山峻嶺，茂林修竹，又有清流激湍，映帶左右，引以為流觴曲水，列坐其次。雖無絲竹管弦之盛，一觴一詠，亦足以暢敘幽情。' },
        { type: 'paragraph', text: '是日也，天朗氣清，惠風和暢。仰觀宇宙之大，俯察品類之盛，所以遊目騁懷，足以極視聽之娛，信可樂也。' },
        { type: 'paragraph', text: '夫人之相與，俯仰一世。或取諸懷抱，悟言一室之內；或因寄所託，放浪形骸之外。雖趣舍萬殊，靜躁不同，當其欣於所遇，暫得於己，快然自足，不知老之將至；及其所之既倦，情隨事遷，感慨係之矣。向之所欣，俯仰之間，已為陳跡，猶不能不以之興懷，況修短隨化，終期於盡！古人云：「死生亦大矣。」豈不痛哉！' },
        { type: 'paragraph', text: '每覽昔人興感之由，若合一契，未嘗不臨文嗟悼，不能喻之於懷。固知一死生為虛誕，齊彭殤為妄作。後之視今，亦猶今之視昔，悲夫！故列敘時人，錄其所述，雖世殊事異，所以興懷，其致一也。後之覽者，亦將有感於斯文。' },

        { type: 'heading', text: '第二章 陋室銘・劉禹錫', level: 1 },
        { type: 'paragraph', text: '山不在高，有仙則名。水不在深，有龍則靈。斯是陋室，惟吾德馨。苔痕上階綠，草色入簾青。談笑有鴻儒，往來無白丁。可以調素琴，閱金經。無絲竹之亂耳，無案牘之勞形。南陽諸葛廬，西蜀子雲亭。孔子云：「何陋之有？」' },

        { type: 'heading', text: '第三章 岳陽樓記・范仲淹', level: 1 },
        { type: 'paragraph', text: '慶曆四年春，滕子京謫守巴陵郡。越明年，政通人和，百廢具興。乃重修岳陽樓，增其舊制，刻唐賢今人詩賦於其上。屬予作文以記之。' },
        { type: 'paragraph', text: '予觀夫巴陵勝狀，在洞庭一湖。銜遠山，吞長江，浩浩湯湯，橫無際涯；朝暉夕陰，氣象萬千。此則岳陽樓之大觀也，前人之述備矣。然則北通巫峽，南極瀟湘，遷客騷人，多會於此，覽物之情，得無異乎？' },
        { type: 'paragraph', text: '若夫霪雨霏霏，連月不開，陰風怒號，濁浪排空；日星隱曜，山岳潛形；商旅不行，檣傾楫摧；薄暮冥冥，虎嘯猿啼。登斯樓也，則有去國懷鄉，憂讒畏譏，滿目蕭然，感極而悲者矣。' },
        { type: 'paragraph', text: '至若春和景明，波瀾不驚，上下天光，一碧萬頃；沙鷗翔集，錦鱗游泳；岸芷汀蘭，郁郁青青。而或長煙一空，皓月千里，浮光躍金，靜影沉璧，漁歌互答，此樂何極！登斯樓也，則有心曠神怡，寵辱偕忘，把酒臨風，其喜洋洋者矣。' },
        { type: 'paragraph', text: '嗟夫！予嘗求古仁人之心，或異二者之為，何哉？不以物喜，不以己悲；居廟堂之高則憂其民，處江湖之遠則憂其君。是進亦憂，退亦憂。然則何時而樂耶？其必曰「先天下之憂而憂，後天下之樂而樂」乎！噫！微斯人，吾誰與歸？' },

        { type: 'heading', text: '第四章 現代版使用指南與致敬', level: 1 },
        { type: 'paragraph', text: '歡迎使用《鶯韻・中文電子書閱覽器》（YingYun）！本軟體受 2004 年經典直排電子書閱覽器所啟發，本著同樣免費分享給華人愛書人的理念，以現代 Windows 10/11 原生技術從零獨立重新打造，保留直排雙頁、書本中縫陰影、書卷紙紋與六種翻頁動畫的閱讀韻味。' },
        { type: 'paragraph', text: '您可以直接將電腦裡的 TXT、EPUB、DOCX、HTML 或 Markdown 檔案拖曳進視窗閱讀，內建編碼自動偵測與 Apache-2.0 開源 OpenCC 繁簡暨台灣慣用語詞庫。滾動滑鼠滾輪、按 PageDown／空白鍵或點擊頁面左右兩側皆可流暢翻頁；按 Alt+Enter 或雙擊書頁即可進入沉浸式全螢幕閱讀模式，按右鍵隨時呼叫快捷選單。' },
        { type: 'paragraph', text: '若您有珍藏的紙張或風景圖片，只需點擊工具列的「紙張背景 → 開啟資料夾…」，將圖片放入 Background 資料夾中，即可隨時換上專屬閱讀背景。本軟體完全免費，歡迎自由分享給喜愛中文閱讀的朋友，祝您開卷有益！' }
      ],
      chapters: [
        { title: '第一章 蘭亭集序・王羲之', blockIndex: 0, level: 1 },
        { title: '第二章 陋室銘・劉禹錫', blockIndex: 5, level: 1 },
        { title: '第三章 岳陽樓記・范仲淹', blockIndex: 7, level: 1 },
        { title: '第四章 現代版使用指南與致敬', blockIndex: 13, level: 1 }
      ],
      totalChars: 1320
    };

    openTabs.push({
      id: demoId,
      book: demoBook,
      encoding: 'UTF-8',
      reflow: false,
      convertMode: 'none',
      layout: null,
      pageIndex: 0,
      charOffset: 0,
      searchQuery: ''
    });
    activateTab(openTabs.length - 1);
  }

  function activateTab(index) {
    if (index < 0 || index >= openTabs.length) {
      activeTabIndex = -1;
      stopAutoFlip();
      els.welcomeView.classList.remove('hidden');
      els.bookViewport.classList.add('hidden');
      renderTabs();
      renderChapters();
      renderBookmarks();
      updateStatusBar();
      if (hasWebView) hostCall('setWindowTitle', { title: '鶯韻・中文電子書閱覽器' }).catch(() => {});
      return;
    }

    activeTabIndex = index;
    const tab = openTabs[activeTabIndex];
    els.welcomeView.classList.add('hidden');
    els.bookViewport.classList.remove('hidden');

    // Sync per-tab toolbar controls
    els.selConvert.value = tab.convertMode || 'none';
    els.selEncoding.value = (tab.encoding || 'auto').toLowerCase();
    els.btnReflow.classList.toggle('active', !!tab.reflow);

    renderTabs();
    // Ensure bookViewport is laid out before measuring page dimensions
    requestAnimationFrame(() => {
      repaginateActiveTab();
      if (hasWebView) hostCall('setWindowTitle', { title: `${tab.book.title} — 鶯韻・中文電子書閱覽器` }).catch(() => {});
    });
  }

  function closeTab(index) {
    if (index < 0 || index >= openTabs.length) return;
    saveCurrentTabProgress();
    openTabs.splice(index, 1);
    if (openTabs.length === 0) {
      activateTab(-1);
    } else if (activeTabIndex >= openTabs.length) {
      activateTab(openTabs.length - 1);
    } else if (activeTabIndex === index) {
      activateTab(activeTabIndex);
    } else {
      if (index < activeTabIndex) activeTabIndex--;
      renderTabs();
    }
  }

  function renderTabs() {
    els.bookTabs.innerHTML = '';
    openTabs.forEach((tab, idx) => {
      const el = document.createElement('div');
      el.className = 'book-tab' + (idx === activeTabIndex ? ' active' : '');
      el.title = tab.book.sourcePath;
      el.innerHTML = `
        <span class="tab-title">${escapeHtml(tab.book.title)}</span>
        <button class="tab-close" title="關閉分頁">✕</button>
      `;
      el.addEventListener('click', (e) => {
        if (e.target.closest('.tab-close')) {
          closeTab(idx);
        } else {
          activateTab(idx);
        }
      });
      els.bookTabs.appendChild(el);
    });
  }

  // ==================== PAGINATION & RENDERING ====================
  function repaginateActiveTab() {
    const tab = getActiveTab();
    if (!tab) return;

    const rect = els.pageContentLeft.getBoundingClientRect();
    if (rect.width < 80 || rect.height < 80) return;

    const layout = paginator.paginate(tab.book, {
      pageWidth: rect.width,
      pageHeight: rect.height,
      padX: settings.padX,
      padY: settings.padY,
      fontFamily: settings.fontFamily,
      fontSize: settings.fontSize,
      bold: settings.bold,
      italic: settings.italic,
      charSpacing: settings.charSpacing,
      lineHeight: settings.lineHeight,
      direction: settings.direction
    });

    tab.layout = layout;

    // Restore exact page matching saved charOffset
    let targetPage = paginator.findPageByCharOffset(layout.pages, tab.charOffset || 0);
    if (settings.spreadMode === 'double') {
      targetPage = targetPage - (targetPage % 2);
    }
    tab.pageIndex = Math.max(0, Math.min(layout.pages.length - 1, targetPage));

    renderChapters();
    renderBookmarks();
    renderSpread(false);
  }

  function renderSinglePageInto(contentEl, footerEl, pageObj, tab) {
    contentEl.innerHTML = '';
    if (!pageObj) {
      footerEl.textContent = '';
      return;
    }

    if (pageObj.isImagePage && pageObj.imageData) {
      const wrap = document.createElement('div');
      wrap.className = 'page-image-wrap';
      const img = document.createElement('img');
      img.src = pageObj.imageData;
      if (pageObj.caption) img.alt = pageObj.caption;
      wrap.appendChild(img);
      if (pageObj.caption) {
        const cap = document.createElement('div');
        cap.className = 'page-image-caption';
        cap.textContent = pageObj.caption;
        wrap.appendChild(cap);
      }
      contentEl.appendChild(wrap);
      footerEl.textContent = `— ${pageObj.index + 1} —`;
      return;
    }

    const isVert = settings.direction === 'vertical';
    const container = document.createElement('div');
    container.className = isVert ? 'page-lines-vertical' : 'page-lines-horizontal';

    const pitch = tab.layout.linePitch;
    const q = tab.searchQuery ? tab.searchQuery.trim() : '';
    const hlBlock = tab.highlightBlockIndex;
    let hlLineCount = 0;

    for (const line of pageObj.lines) {
      const div = document.createElement('div');
      const bType = line.blockType || (line.isHeading ? 'heading' : 'paragraph');
      let cls = isVert ? 'v-col' : 'h-line';

      if (line.isHeading) cls += ` is-heading h-lvl-${line.headingLevel || 1}`;
      else if (line.isDivider || bType === 'divider') cls += ' is-divider';
      else if (bType === 'quote') cls += ' is-quote';
      else if (bType === 'code') cls += ' is-code';
      else if (bType === 'list') cls += ' is-list';
      else if (bType === 'table') cls += line.isTableHeader ? ' is-table is-table-header' : ' is-table';
      if (line.isRtlLine) cls += ' is-rtl-line';
      if (line.isThaiLine) cls += ' is-thai-line';

      if (hlBlock !== undefined && hlBlock !== null && !line.isBlank && !line.isDivider && line.blockIndex === hlBlock) {
        if (line.isHeading || hlLineCount === 0) {
          cls += ' chapter-jump-hl';
          hlLineCount++;
        }
      }

      div.className = cls;
      div.dataset.blockIndex = String(line.blockIndex);
      if (isVert) {
        div.style.width = `${pitch}px`;
      } else {
        div.style.height = `${pitch}px`;
      }
      if (line.effFontSize && line.effFontSize !== settings.fontSize) {
        div.style.fontSize = `${line.effFontSize}px`;
      }

      if (line.isDivider || bType === 'divider') {
        div.innerHTML = '<span class="md-hr"></span>';
      } else if (line.isBlank) {
        div.innerHTML = '&nbsp;';
      } else if (line.styles) {
        div.innerHTML = renderStyledLineHtml(line.text, line.styles, q);
      } else if (q && line.text.toLowerCase().includes(q.toLowerCase())) {
        div.innerHTML = highlightMatches(line.text, q);
      } else {
        div.textContent = line.text;
      }

      if (bType === 'code' && line.meta) {
        const badge = document.createElement('span');
        badge.className = 'code-lang-badge';
        badge.textContent = line.meta;
        div.appendChild(badge);
      }

      container.appendChild(div);
    }

    contentEl.appendChild(container);
    footerEl.textContent = `— ${pageObj.index + 1} —`;
  }

  function renderStyledLineHtml(text, styles, query) {
    let html = '';
    const n = text.length;
    let i = 0;
    while (i < n) {
      const mask = styles[i] || 0;
      let j = i + 1;
      while (j < n && (styles[j] || 0) === mask) j++;

      const segment = text.slice(i, j);
      const inner = (query && segment.toLowerCase().includes(query.toLowerCase()))
        ? highlightMatches(segment, query)
        : escapeHtml(segment);

      if (mask === 0) {
        html += inner;
      } else {
        const classes = [];
        if (mask & 1) classes.push('md-b');
        if (mask & 2) classes.push('md-i');
        if (mask & 4) classes.push('md-c');
        if (mask & 8) classes.push('md-s');
        html += `<span class="${classes.join(' ')}">${inner}</span>`;
      }
      i = j;
    }
    return html;
  }

  function highlightMatches(text, query) {
    const escaped = query.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
    const rx = new RegExp(`(${escaped})`, 'gi');
    return escapeHtml(text).replace(rx, '<span class="search-hl">$1</span>');
  }

  function renderSpread(animate = false, forward = true) {
    const tab = getActiveTab();
    if (!tab || !tab.layout) return;

    const pages = tab.layout.pages;
    const isDouble = settings.spreadMode === 'double';
    const isVert = settings.direction === 'vertical';
    const isRtlBook = isVert || settings.direction === 'horizontal-rtl';

    let oldSnap = null;
    if (animate && settings.flipAnim !== 'none') {
      oldSnap = animator.captureSnapshot();
    } else {
      animator.cancel();
    }

    // Random background on page flip (if enabled)
    if (animate && settings.randomBg && backgrounds.length > 1) {
      const randomItem = backgrounds[Math.floor(Math.random() * backgrounds.length)];
      settings.bgType = 'image';
      settings.bgImageUrl = randomItem.url;
      applyBackgroundLayer(randomItem.url);
    }

    const p0 = pages[tab.pageIndex] || null;
    const p1 = isDouble ? (pages[tab.pageIndex + 1] || null) : null;

    if (!isDouble) {
      renderSinglePageInto(els.pageContentLeft, els.pageFooterLeft, p0, tab);
      renderSinglePageInto(els.pageContentRight, els.pageFooterRight, null, tab);
    } else if (isRtlBook) {
      // Right-to-Left Book (Vertical Chinese/Japanese OR Horizontal Persian/Arabic):
      // RIGHT page = earlier page (p0), LEFT page = next page (p1)
      renderSinglePageInto(els.pageContentRight, els.pageFooterRight, p0, tab);
      renderSinglePageInto(els.pageContentLeft, els.pageFooterLeft, p1, tab);
    } else {
      // Left-to-Right Book (Horizontal English/Korean/Chinese):
      // LEFT page = earlier page (p0), RIGHT page = next page (p1)
      renderSinglePageInto(els.pageContentLeft, els.pageFooterLeft, p0, tab);
      renderSinglePageInto(els.pageContentRight, els.pageFooterRight, p1, tab);
    }

    if (p0) {
      tab.charOffset = p0.startChar;
    }

    if (oldSnap) {
      animator.play(oldSnap, {
        type: settings.flipAnim,
        duration: settings.animSpeed,
        forward,
        isVertical: isVert,
        isRtlBook,
        isDouble
      });
    }

    updateStatusBar();
    highlightActiveChapter();
    saveCurrentTabProgress();
  }

  // ==================== NAVIGATION ====================
  function getStepSize() {
    return settings.spreadMode === 'double' ? 2 : 1;
  }

  function nextPage() {
    const tab = getActiveTab();
    if (!tab || !tab.layout) return false;
    const step = getStepSize();
    const maxStart = tab.layout.pages.length - 1;
    let nextIdx = tab.pageIndex + step;
    if (nextIdx > maxStart) {
      showToast('已達本書最末頁');
      stopAutoFlip();
      return false;
    }
    if (settings.spreadMode === 'double') nextIdx -= (nextIdx % 2);
    tab.selectedChapterIdx = null;
    tab.highlightBlockIndex = null;
    tab.pageIndex = nextIdx;
    renderSpread(true, true);
    resetAutoFlipTick();
    return true;
  }

  function prevPage() {
    const tab = getActiveTab();
    if (!tab || !tab.layout) return false;
    const step = getStepSize();
    if (tab.pageIndex <= 0) {
      showToast('已在第一頁');
      return false;
    }
    let prevIdx = Math.max(0, tab.pageIndex - step);
    if (settings.spreadMode === 'double') prevIdx -= (prevIdx % 2);
    tab.selectedChapterIdx = null;
    tab.highlightBlockIndex = null;
    tab.pageIndex = prevIdx;
    renderSpread(true, false);
    resetAutoFlipTick();
    return true;
  }

  let chapterHlTimer = null;

  function jumpToChapter(chapterIdx, ch, pageIdx) {
    const tab = getActiveTab();
    if (!tab || !tab.layout) return;

    tab.selectedChapterIdx = chapterIdx;
    tab.highlightBlockIndex = ch.blockIndex;
    clearTimeout(chapterHlTimer);
    chapterHlTimer = setTimeout(() => {
      if (tab.highlightBlockIndex === ch.blockIndex) {
        tab.highlightBlockIndex = null;
      }
    }, 3000);

    let clamped = Math.max(0, Math.min(tab.layout.pages.length - 1, pageIdx));
    if (settings.spreadMode === 'double') clamped -= (clamped % 2);

    if (clamped === tab.pageIndex) {
      // Already on the same page/spread: re-render cleanly to trigger the target line highlight pulse!
      renderSpread(false);
    } else {
      const forward = clamped > tab.pageIndex;
      tab.pageIndex = clamped;
      renderSpread(true, forward);
    }
    resetAutoFlipTick();
  }

  function goToPage(pageIdx, animate = true) {
    const tab = getActiveTab();
    if (!tab || !tab.layout) return;
    let clamped = Math.max(0, Math.min(tab.layout.pages.length - 1, pageIdx));
    if (settings.spreadMode === 'double') clamped -= (clamped % 2);
    if (clamped === tab.pageIndex) return;
    const forward = clamped > tab.pageIndex;
    tab.selectedChapterIdx = null;
    tab.highlightBlockIndex = null;
    tab.pageIndex = clamped;
    renderSpread(animate, forward);
    resetAutoFlipTick();
  }

  function goFirstPage() { goToPage(0, true); }
  function goLastPage() {
    const tab = getActiveTab();
    if (!tab || !tab.layout) return;
    goToPage(tab.layout.pages.length - 1, true);
  }

  // Visual Left / Right click or edge-arrow navigation:
  // In Vertical RTL mode, LEFT advances to NEXT page, RIGHT returns to PREV page!
  // In Horizontal LTR mode, LEFT returns to PREV page, RIGHT advances to NEXT page!
  function navigateVisualSide(side) {
    const isRtlBook = settings.direction === 'vertical' || settings.direction === 'horizontal-rtl';
    if (side === 'left') {
      if (isRtlBook) nextPage();
      else prevPage();
    } else {
      if (isRtlBook) prevPage();
      else nextPage();
    }
  }

  async function openAdjacentFile(direction) {
    const tab = getActiveTab();
    if (!tab || tab.book.isUrl || tab.book.format === 'demo') {
      showToast('目前開啟的不是本機檔案');
      return;
    }
    try {
      const res = await hostCall('findAdjacentFile', { path: tab.book.sourcePath, direction });
      if (res && res.path) {
        await openLocalFile(res.path);
      } else {
        showToast(direction > 0 ? '找不到下一個檔案' : '找不到上一個檔案');
      }
    } catch (err) {
      showToast(err.message);
    }
  }

  // ==================== STATUS BAR, CHAPTERS, SEARCH, BOOKMARKS ====================
  function updateStatusBar() {
    const tab = getActiveTab();
    if (!tab || !tab.layout) {
      els.statusChapter.textContent = t('statusReady');
      els.statusMeta.classList.add('hidden');
      els.statusConvertBadge.classList.add('hidden');
      els.pageSlider.disabled = true;
      els.pageSlider.max = 0;
      els.pageSlider.value = 0;
      els.statusPageInfo.textContent = t('statusPageSingle', { p1: 0, total: 0 });
      els.statusPercent.textContent = '0.0%';
      return;
    }

    const totalPages = tab.layout.pages.length;
    const isDouble = settings.spreadMode === 'double';
    const p1 = tab.pageIndex + 1;
    const p2 = Math.min(totalPages, p1 + 1);
    els.statusPageInfo.textContent = (isDouble && p2 > p1)
      ? t('statusPageDouble', { p1, p2, total: totalPages })
      : t('statusPageSingle', { p1, total: totalPages });

    const pct = totalPages <= 1 ? 100 : ((Math.min(totalPages, isDouble ? p2 : p1) / totalPages) * 100);
    els.statusPercent.textContent = `${pct.toFixed(1)}%`;

    els.pageSlider.disabled = false;
    els.pageSlider.max = Math.max(0, totalPages - 1);
    els.pageSlider.value = tab.pageIndex;

    // Active chapter title
    const chTitle = findCurrentChapterTitle(tab);
    els.statusChapter.textContent = chTitle || tab.book.title;

    els.statusMeta.textContent = `${tab.book.format.toUpperCase()} · ${tab.book.detectedEncoding}`;
    els.statusMeta.classList.remove('hidden');

    const convLabels = { s2tw: t('badgeS2tw'), s2t: t('badgeS2t'), t2s: t('badgeT2s') };
    if (tab.convertMode && tab.convertMode !== 'none') {
      els.statusConvertBadge.textContent = convLabels[tab.convertMode] || tab.convertMode;
      els.statusConvertBadge.classList.remove('hidden');
    } else {
      els.statusConvertBadge.classList.add('hidden');
    }
  }

  function findCurrentChapterTitle(tab) {
    if (!tab || !tab.layout || !tab.book.chapters.length) return '';
    if (tab.selectedChapterIdx !== undefined && tab.selectedChapterIdx !== null && tab.book.chapters[tab.selectedChapterIdx]) {
      return tab.book.chapters[tab.selectedChapterIdx].title;
    }
    const curPage = tab.pageIndex;
    let active = '';
    for (const ch of tab.book.chapters) {
      const chPage = tab.layout.blockToPage[ch.blockIndex] ?? 0;
      if (chPage <= curPage) active = ch.title;
      else break;
    }
    return active;
  }

  function renderChapters() {
    const tab = getActiveTab();
    els.chapterList.innerHTML = '';
    if (!tab || !tab.layout) {
      els.chapterCountLabel.textContent = t('noBookOpen');
      return;
    }
    const chapters = tab.book.chapters || [];
    els.chapterCountLabel.textContent = chapters.length > 0
      ? t('chapterCount', { count: chapters.length })
      : t('noChapters');

    if (chapters.length === 0) {
      els.chapterList.innerHTML = `<div class="help-note" style="padding:12px">${escapeHtml(t('noChaptersHint'))}</div>`;
      return;
    }

    const frag = document.createDocumentFragment();
    chapters.forEach((ch, idx) => {
      const pageIdx = tab.layout.blockToPage[ch.blockIndex] ?? 0;
      const item = document.createElement('div');
      item.className = `panel-item level-${Math.min(3, ch.level || 1)}`;
      item.dataset.chIdx = String(idx);
      item.dataset.pageIdx = String(pageIdx);
      item.innerHTML = `
        <span class="item-title" title="${escapeHtml(ch.title)}">${escapeHtml(ch.title)}</span>
        <span class="item-sub">P.${pageIdx + 1}</span>
      `;
      item.addEventListener('click', () => jumpToChapter(idx, ch, pageIdx));
      frag.appendChild(item);
    });
    els.chapterList.appendChild(frag);
    highlightActiveChapter();
  }

  function highlightActiveChapter() {
    const tab = getActiveTab();
    if (!tab || !tab.layout) return;
    const items = els.chapterList.querySelectorAll('.panel-item');
    let activeEl = null;
    if (tab.selectedChapterIdx !== undefined && tab.selectedChapterIdx !== null) {
      for (const el of items) {
        const isSel = Number(el.dataset.chIdx) === tab.selectedChapterIdx;
        el.classList.toggle('active', isSel);
      }
      return;
    }
    for (const el of items) {
      el.classList.remove('active');
      const p = Number(el.dataset.pageIdx);
      if (p <= tab.pageIndex) activeEl = el;
    }
    if (activeEl) {
      activeEl.classList.add('active');
    }
  }

  function performSearch() {
    const tab = getActiveTab();
    const query = els.inpSearch.value.trim();
    els.searchResults.innerHTML = '';

    if (!tab || !tab.layout) {
      els.searchStatus.textContent = '請先開啟一本電子書';
      return;
    }
    tab.searchQuery = query;
    if (!query) {
      els.searchStatus.textContent = '已清除搜尋高亮';
      renderSpread(false);
      return;
    }

    const lowerQ = query.toLowerCase();
    const hits = [];
    const maxHits = 300;

    for (const page of tab.layout.pages) {
      if (page.isImagePage) continue;
      for (const line of page.lines) {
        if (!line.text) continue;
        const pos = line.text.toLowerCase().indexOf(lowerQ);
        if (pos >= 0) {
          hits.push({
            pageIndex: page.index,
            snippet: line.text
          });
          if (hits.length >= maxHits) break;
        }
      }
      if (hits.length >= maxHits) break;
    }

    els.searchStatus.textContent = hits.length >= maxHits
      ? `找到超過 ${maxHits} 處相符（顯示前 ${maxHits} 筆）`
      : `共找到 ${hits.length} 處相符`;

    const frag = document.createDocumentFragment();
    for (const h of hits) {
      const div = document.createElement('div');
      div.className = 'search-result-item';
      div.innerHTML = `
        <div class="search-snippet">${highlightMatches(h.snippet, query)}</div>
        <div class="item-sub">第 ${h.pageIndex + 1} 頁</div>
      `;
      div.addEventListener('click', () => {
        goToPage(h.pageIndex, true);
        renderSpread(false);
      });
      frag.appendChild(div);
    }
    els.searchResults.appendChild(frag);
    renderSpread(false);
  }

  // Bookmarks
  function addBookmarkAtCurrentPage() {
    const tab = getActiveTab();
    if (!tab || !tab.layout) {
      showToast('請先開啟電子書');
      return;
    }
    const page = tab.layout.pages[tab.pageIndex];
    const firstNonBlank = page.lines.find(l => l.text && l.text.trim().length > 0);
    const snippet = firstNonBlank ? firstNonBlank.text.trim().slice(0, 18) : `第 ${tab.pageIndex + 1} 頁`;
    const list = readingState.bookmarks[tab.id] || [];
    list.unshift({
      id: `bm_${Date.now()}`,
      charOffset: page.startChar,
      label: snippet,
      pageHint: tab.pageIndex + 1,
      createdAt: Date.now()
    });
    readingState.bookmarks[tab.id] = list;
    persistReadingState();
    renderBookmarks();
    showToast(`已加入書籤：「${snippet}」`);
  }

  function renderBookmarks() {
    const tab = getActiveTab();
    els.bookmarkList.innerHTML = '';
    if (!tab || !tab.layout) {
      els.bookmarkList.innerHTML = '<div class="help-note" style="padding:12px">開啟書籍後可隨時按 Ctrl+D 加入書籤。</div>';
      return;
    }
    const list = readingState.bookmarks[tab.id] || [];
    if (list.length === 0) {
      els.bookmarkList.innerHTML = '<div class="help-note" style="padding:12px">尚無書籤，點上方按鈕或按 Ctrl+D 加入目前位置。</div>';
      return;
    }
    for (const bm of list) {
      const pIdx = paginator.findPageByCharOffset(tab.layout.pages, bm.charOffset);
      const item = document.createElement('div');
      item.className = 'panel-item bm-row';
      item.innerHTML = `
        <span class="item-title" title="${escapeHtml(bm.label)}">${escapeHtml(bm.label)}</span>
        <span class="item-sub">P.${pIdx + 1}</span>
        <button class="bm-del" title="刪除書籤">✕</button>
      `;
      item.addEventListener('click', (e) => {
        if (e.target.closest('.bm-del')) {
          readingState.bookmarks[tab.id] = list.filter(x => x.id !== bm.id);
          persistReadingState();
          renderBookmarks();
        } else {
          goToPage(pIdx, true);
        }
      });
      els.bookmarkList.appendChild(item);
    }
  }

  // Reading Progress & Recent Shelf
  function saveCurrentTabProgress() {
    const tab = getActiveTab();
    if (!tab || !tab.layout || !settings.rememberPos) return;
    const total = tab.layout.pages.length;
    const pct = total <= 1 ? 100 : ((tab.pageIndex + 1) / total) * 100;
    readingState.positions[tab.id] = {
      charOffset: tab.charOffset || 0,
      percent: Number(pct.toFixed(1)),
      updatedAt: Date.now()
    };
    const rec = readingState.recent.find(r => r.id === tab.id);
    if (rec) rec.percent = Number(pct.toFixed(1));
    persistReadingState();
  }

  function addRecentBook(book, percent) {
    if (book.format === 'demo') return;
    readingState.recent = readingState.recent.filter(r => r.id !== book.id);
    readingState.recent.unshift({
      id: book.id,
      path: book.sourcePath,
      title: book.title,
      format: book.format,
      isUrl: book.isUrl,
      percent: percent || 0,
      openedAt: Date.now()
    });
    if (readingState.recent.length > 12) readingState.recent.length = 12;
    persistReadingState();
    renderRecentBooks();
  }

  function renderRecentBooks() {
    els.recentGrid.innerHTML = '';
    if (!readingState.recent || readingState.recent.length === 0) {
      els.recentSection.classList.add('hidden');
      return;
    }
    els.recentSection.classList.remove('hidden');
    for (const r of readingState.recent) {
      const card = document.createElement('div');
      card.className = 'recent-card';
      card.title = r.path;
      card.innerHTML = `
        <div class="recent-card-title">${escapeHtml(r.title)}</div>
        <div class="recent-card-meta">
          <span>${escapeHtml((r.format || 'txt').toUpperCase())}</span>
          <span>${Number(r.percent || 0).toFixed(0)}%</span>
        </div>
        <div class="recent-progress-track">
          <div class="recent-progress-fill" style="width:${Math.min(100, r.percent || 0)}%"></div>
        </div>
      `;
      card.addEventListener('click', () => {
        if (r.isUrl) openUrlBook(r.path);
        else openLocalFile(r.path);
      });
      els.recentGrid.appendChild(card);
    }
  }

  // ==================== FOLDER BROWSER ====================
  async function loadFolder(path) {
    if (!hasWebView) return;
    try {
      const filter = els.selFileFilter.value || 'all';
      const res = await hostCall('listDir', { path, filter });
      currentFolder = res.currentPath;
      currentParentFolder = res.parentPath;
      els.inpDirPath.value = currentFolder;

      // Sync drive selector
      const rootDrive = currentFolder.slice(0, 3).toUpperCase();
      for (const opt of els.selDrive.options) {
        if (opt.value.toUpperCase() === rootDrive) {
          els.selDrive.value = opt.value;
          break;
        }
      }

      els.fileList.innerHTML = '';
      if (!res.entries || res.entries.length === 0) {
        els.fileList.innerHTML = '<div class="help-note" style="padding:12px">此資料夾內無支援的電子書檔案</div>';
        return;
      }

      const frag = document.createDocumentFragment();
      for (const entry of res.entries) {
        const div = document.createElement('div');
        div.className = 'panel-item';
        const icon = entry.isDirectory ? '📁 ' : '📖 ';
        div.innerHTML = `
          <span class="item-title" title="${escapeHtml(entry.fullPath)}">${icon}${escapeHtml(entry.name)}</span>
          <span class="item-sub">${entry.isDirectory ? '' : formatFileSize(entry.size)}</span>
        `;
        div.addEventListener('dblclick', () => {
          if (entry.isDirectory) loadFolder(entry.fullPath);
          else openLocalFile(entry.fullPath);
        });
        div.addEventListener('click', () => {
          if (entry.isDirectory) loadFolder(entry.fullPath);
        });
        frag.appendChild(div);
      }
      els.fileList.appendChild(frag);
    } catch (err) {
      showToast(`讀取資料夾失敗：${err.message}`);
    }
  }

  // ==================== AUTO FLIP ====================
  function toggleAutoFlip() {
    if (autoFlipTimer) {
      stopAutoFlip();
      showToast('已停止自動翻頁');
    } else {
      if (!getActiveTab()) {
        showToast('請先開啟電子書');
        return;
      }
      autoFlipCountdown = settings.autoFlipSec;
      els.btnAutoFlip.classList.add('active');
      els.lblAutoFlip.textContent = '停止自動';
      els.statusAutoFlip.classList.remove('hidden');
      updateAutoFlipBadge();
      autoFlipTimer = setInterval(() => {
        autoFlipCountdown--;
        if (autoFlipCountdown <= 0) {
          const moved = nextPage();
          if (moved) autoFlipCountdown = settings.autoFlipSec;
        }
        updateAutoFlipBadge();
      }, 1000);
      showToast(`已啟動自動翻頁（每 ${settings.autoFlipSec} 秒翻頁）`);
    }
  }

  function stopAutoFlip() {
    if (autoFlipTimer) {
      clearInterval(autoFlipTimer);
      autoFlipTimer = null;
    }
    els.btnAutoFlip.classList.remove('active');
    els.lblAutoFlip.textContent = '自動翻頁';
    els.statusAutoFlip.classList.add('hidden');
  }

  function resetAutoFlipTick() {
    if (autoFlipTimer) {
      autoFlipCountdown = settings.autoFlipSec;
      updateAutoFlipBadge();
    }
  }

  function updateAutoFlipBadge() {
    els.statusAutoFlip.textContent = `自動翻頁 ${autoFlipCountdown}s`;
  }

  // ==================== FULLSCREEN & SAVE AS ====================
  async function setFullscreen(enable) {
    isFullscreen = !!enable;
    document.body.classList.toggle('is-fullscreen', isFullscreen);
    els.topChrome.classList.remove('fs-reveal');
    els.statusBar.classList.remove('fs-reveal');
    if (hasWebView) {
      try { await hostCall('setFullscreen', { enable: isFullscreen }); } catch (_) {}
    }
    setTimeout(() => repaginateActiveTab(), 120);
    if (isFullscreen) {
      showToast('已進入全螢幕模式（按 Esc、Alt+Enter 或雙擊書頁離開）');
    }
  }

  async function reloadActiveTabWithOptions(overrides) {
    const tab = getActiveTab();
    if (!tab) return;
    if (tab.book.format === 'demo') {
      if (overrides.convertMode !== undefined && overrides.convertMode !== 'none' && hasWebView) {
        // Convert demo book blocks live
        for (let i = 0; i < tab.book.blocks.length; i++) {
          const b = tab.book.blocks[i];
          if (b.text) {
            const res = await hostCall('convertText', {
              text: b.text,
              mode: overrides.convertMode,
              useTwPhrases: settings.useTwPhrases
            });
            b.text = res.text;
          }
        }
        tab.convertMode = overrides.convertMode;
        repaginateActiveTab();
        showToast('已套用繁簡轉換');
      }
      return;
    }

    const opts = {
      reload: true,
      encoding: overrides.encoding !== undefined ? overrides.encoding : tab.encoding,
      reflow: overrides.reflow !== undefined ? overrides.reflow : tab.reflow,
      convertMode: overrides.convertMode !== undefined ? overrides.convertMode : tab.convertMode,
      preserveCharOffset: tab.charOffset
    };

    if (tab.book.isUrl) {
      await openUrlBook(tab.book.sourcePath, opts);
    } else {
      await openLocalFile(tab.book.sourcePath, opts);
    }
  }

  async function saveCurrentBookAsText() {
    const tab = getActiveTab();
    if (!tab) {
      showToast('尚未開啟書籍');
      return;
    }
    const content = tab.book.blocks
      .filter(b => b.type !== 'image' && b.text)
      .map(b => b.text)
      .join('\r\n\r\n');

    try {
      const res = await hostCall('saveTextDialog', {
        defaultName: tab.book.title,
        content,
        encoding: 'utf-8'
      });
      if (res && res.saved) {
        showToast(`已儲存至 ${res.path}`);
      }
    } catch (err) {
      showToast(`儲存失敗：${err.message}`);
    }
  }

  // ==================== EVENT BINDINGS ====================
  function bindEvents() {
    // Open file buttons
    const triggerOpenFile = async () => {
      if (!hasWebView) {
        showToast('請於桌面程式中開啟本機檔案');
        return;
      }
      const paths = await hostCall('openFileDialog');
      if (Array.isArray(paths) && paths.length > 0) {
        for (const p of paths) await openLocalFile(p);
      }
    };
    $('btnOpenFile').addEventListener('click', triggerOpenFile);
    $('btnOpenFileTop').addEventListener('click', triggerOpenFile);
    $('btnWelcomeOpen').addEventListener('click', triggerOpenFile);
    $('btnWelcomeDemo').addEventListener('click', openDemoBook);

    // Open URL modal
    const openUrlModal = () => {
      els.urlModal.classList.remove('hidden');
      setTimeout(() => $('inpUrl').focus(), 40);
    };
    $('btnOpenUrl').addEventListener('click', openUrlModal);
    $('btnWelcomeUrl').addEventListener('click', openUrlModal);
    $('btnConfirmUrl').addEventListener('click', () => {
      const url = $('inpUrl').value.trim();
      if (!url) return;
      els.urlModal.classList.add('hidden');
      openUrlBook(url);
    });
    $('inpUrl').addEventListener('keydown', (e) => {
      if (e.key === 'Enter') $('btnConfirmUrl').click();
    });

    // Save As
    $('btnSaveAs').addEventListener('click', saveCurrentBookAsText);

    // Fullscreen
    $('btnFullscreen').addEventListener('click', () => setFullscreen(!isFullscreen));

    // Sidebar toggle & tabs
    els.btnToggleSidebar.addEventListener('click', () => {
      settings.sidebarOpen = !settings.sidebarOpen;
      applyAllVisualSettings();
      persistSettings();
      setTimeout(() => repaginateActiveTab(), 230);
    });

    document.querySelectorAll('.side-tab').forEach(btn => {
      btn.addEventListener('click', () => {
        const target = btn.dataset.panel;
        document.querySelectorAll('.side-tab').forEach(b => b.classList.toggle('active', b === btn));
        document.querySelectorAll('.side-panel').forEach(p => p.classList.toggle('active', p.id === `panel-${target}`));
      });
    });

    // Folder controls
    els.selDrive.addEventListener('change', () => loadFolder(els.selDrive.value));
    $('btnDirUp').addEventListener('click', () => {
      if (currentParentFolder) loadFolder(currentParentFolder);
    });
    els.inpDirPath.addEventListener('keydown', (e) => {
      if (e.key === 'Enter') loadFolder(els.inpDirPath.value.trim());
    });
    els.selFileFilter.addEventListener('change', () => loadFolder(currentFolder));

    // Search
    $('btnDoSearch').addEventListener('click', performSearch);
    els.inpSearch.addEventListener('keydown', (e) => {
      if (e.key === 'Enter') performSearch();
    });

    // Bookmarks
    $('btnAddBookmark').addEventListener('click', addBookmarkAtCurrentPage);
    $('btnPanelAddBm').addEventListener('click', addBookmarkAtCurrentPage);

    // Recent clear
    $('btnClearRecent').addEventListener('click', () => {
      readingState.recent = [];
      persistReadingState();
      renderRecentBooks();
    });

    // Direction & Spread toggles (cycles Vertical -> Horizontal LTR -> Horizontal RTL)
    els.btnDirection.addEventListener('click', () => {
      const order = ['vertical', 'horizontal', 'horizontal-rtl'];
      const next = order[(order.indexOf(settings.direction) + 1) % order.length];
      settings.direction = next;
      applyAllVisualSettings();
      persistSettings();
      repaginateActiveTab();
      const msgKey = next === 'vertical'
        ? 'toastDirVertical'
        : (next === 'horizontal-rtl' ? 'toastDirRtl' : 'toastDirHorizontal');
      showToast(t(msgKey));
    });

    // Quick Language Switcher in Top Bar & Settings Modal
    els.selQuickLang?.addEventListener('change', () => {
      applyLanguage(els.selQuickLang.value, true);
      els.selQuickLang.blur();
    });
    $('optLanguage')?.addEventListener('change', () => {
      applyLanguage($('optLanguage').value, true);
    });

    els.btnSpreadMode.addEventListener('click', () => {
      settings.spreadMode = settings.spreadMode === 'double' ? 'single' : 'double';
      applyAllVisualSettings();
      persistSettings();
      setTimeout(() => repaginateActiveTab(), 40);
    });

    // Prev / Next File
    $('btnPrevFile').addEventListener('click', () => openAdjacentFile(-1));
    $('btnNextFile').addEventListener('click', () => openAdjacentFile(1));

    // Quick typography controls
    els.selQuickFont.addEventListener('change', () => {
      settings.fontFamily = els.selQuickFont.value;
      applyAllVisualSettings();
      persistSettings();
      repaginateActiveTab();
      els.selQuickFont.blur();
    });
    $('btnFontDec').addEventListener('click', () => {
      settings.fontSize = Math.max(14, settings.fontSize - 1);
      applyAllVisualSettings();
      persistSettings();
      repaginateActiveTab();
    });
    $('btnFontInc').addEventListener('click', () => {
      settings.fontSize = Math.min(42, settings.fontSize + 1);
      applyAllVisualSettings();
      persistSettings();
      repaginateActiveTab();
    });
    els.btnBold.addEventListener('click', () => {
      settings.bold = !settings.bold;
      applyAllVisualSettings();
      persistSettings();
      repaginateActiveTab();
    });
    els.btnItalic.addEventListener('click', () => {
      settings.italic = !settings.italic;
      applyAllVisualSettings();
      persistSettings();
      repaginateActiveTab();
    });

    // Convert / Encoding / Reflow
    els.selConvert.addEventListener('change', () => {
      reloadActiveTabWithOptions({ convertMode: els.selConvert.value });
      els.selConvert.blur();
    });
    els.selEncoding.addEventListener('change', () => {
      reloadActiveTabWithOptions({ encoding: els.selEncoding.value });
      els.selEncoding.blur();
    });
    els.btnReflow.addEventListener('click', () => {
      const tab = getActiveTab();
      if (!tab) return;
      reloadActiveTabWithOptions({ reflow: !tab.reflow });
    });

    // Auto flip
    els.btnAutoFlip.addEventListener('click', toggleAutoFlip);

    // Quick Background Popover
    $('btnQuickBg').addEventListener('click', (e) => {
      e.stopPropagation();
      els.bgPopover.classList.toggle('hidden');
      if (!els.bgPopover.classList.contains('hidden')) populateBackgroundPopover();
    });
    $('btnOpenBgFolder').addEventListener('click', async () => {
      if (hasWebView) await hostCall('openBackgroundFolder');
    });
    $('btnRefreshBg').addEventListener('click', async () => {
      if (!hasWebView) return;
      backgrounds = await hostCall('getBackgrounds');
      populateBackgroundPopover();
      showToast(`已掃描 ${backgrounds.length} 張背景材質圖`);
    });
    els.chkRandomBg.addEventListener('change', () => {
      settings.randomBg = els.chkRandomBg.checked;
      syncSettingsModalInputs();
      persistSettings();
    });
    els.chkSpineGradient.addEventListener('change', () => {
      settings.spineGradient = els.chkSpineGradient.checked;
      applyAllVisualSettings();
      persistSettings();
    });

    // Jump Page Modal
    const openJumpModal = () => {
      const tab = getActiveTab();
      if (!tab || !tab.layout) return;
      $('lblJumpMax').textContent = String(tab.layout.pages.length);
      $('inpJumpPage').max = String(tab.layout.pages.length);
      $('inpJumpPage').value = String(tab.pageIndex + 1);
      els.jumpModal.classList.remove('hidden');
      setTimeout(() => $('inpJumpPage').select(), 40);
    };
    $('btnJumpPage').addEventListener('click', openJumpModal);
    $('btnConfirmJump').addEventListener('click', () => {
      const num = parseInt($('inpJumpPage').value, 10);
      if (!isNaN(num) && num >= 1) {
        goToPage(num - 1, true);
      }
      els.jumpModal.classList.add('hidden');
    });
    $('inpJumpPage').addEventListener('keydown', (e) => {
      if (e.key === 'Enter') $('btnConfirmJump').click();
    });

    // Settings & About Modal
    const openSettingsTab = (tabId) => {
      syncSettingsModalInputs();
      document.querySelectorAll('.set-nav-btn').forEach(b => b.classList.toggle('active', b.dataset.tab === tabId));
      document.querySelectorAll('.set-panel').forEach(p => p.classList.toggle('active', p.id === tabId));
      els.settingsModal.classList.remove('hidden');
    };
    $('btnSettings').addEventListener('click', () => openSettingsTab('set-typography'));
    $('btnAbout').addEventListener('click', () => openSettingsTab('set-about'));

    const openLegacyHelp = async () => {
      if (!hasWebView) return;
      try {
        await hostCall('openLegacyHelp');
      } catch (err) {
        showToast(err.message);
      }
    };
    $('btnOpenLegacyHelpSide')?.addEventListener('click', openLegacyHelp);
    $('btnOpenLegacyHelpModal')?.addEventListener('click', openLegacyHelp);

    document.querySelectorAll('.set-nav-btn').forEach(btn => {
      btn.addEventListener('click', () => {
        const id = btn.dataset.tab;
        document.querySelectorAll('.set-nav-btn').forEach(b => b.classList.toggle('active', b === btn));
        document.querySelectorAll('.set-panel').forEach(p => p.classList.toggle('active', p.id === id));
      });
    });

    // Close modals
    document.querySelectorAll('[data-close]').forEach(btn => {
      btn.addEventListener('click', () => $(btn.dataset.close).classList.add('hidden'));
    });
    [els.settingsModal, els.urlModal, els.jumpModal].forEach(backdrop => {
      backdrop.addEventListener('click', (e) => {
        if (e.target === backdrop) backdrop.classList.add('hidden');
      });
    });

    bindSettingsControls();

    // Book edge arrows & click-to-flip & double-click fullscreen
    $('btnNavLeft').addEventListener('click', () => navigateVisualSide('left'));
    $('btnNavRight').addEventListener('click', () => navigateVisualSide('right'));

    els.slotLeft.addEventListener('click', (e) => {
      if (!settings.clickFlip) return;
      if (window.getSelection && window.getSelection().toString().length > 0) return;
      if (settings.spreadMode === 'single') {
        const rect = els.slotLeft.getBoundingClientRect();
        const side = (e.clientX - rect.left) < rect.width * 0.5 ? 'left' : 'right';
        navigateVisualSide(side);
      } else {
        navigateVisualSide('left');
      }
    });

    els.slotRight.addEventListener('click', () => {
      if (!settings.clickFlip) return;
      if (window.getSelection && window.getSelection().toString().length > 0) return;
      navigateVisualSide('right');
    });

    els.bookSurface.addEventListener('dblclick', (e) => {
      if (window.getSelection) window.getSelection().removeAllRanges();
      setFullscreen(!isFullscreen);
    });

    // Mouse wheel page flipping
    els.bookViewport.addEventListener('wheel', (e) => {
      if (!settings.wheelFlip || !getActiveTab()) return;
      e.preventDefault();
      const now = performance.now();
      if (now < wheelLockUntil) return;
      wheelLockUntil = now + 130;
      if (e.deltaY > 0) nextPage();
      else if (e.deltaY < 0) prevPage();
    }, { passive: false });

    // Page scrubber slider
    els.pageSlider.addEventListener('input', () => {
      goToPage(parseInt(els.pageSlider.value, 10), false);
    });
    els.pageSlider.addEventListener('change', () => {
      els.pageSlider.blur();
    });

    // Right-click Context Menu on Book Surface
    els.bookSurface.addEventListener('contextmenu', (e) => {
      e.preventDefault();
      els.bgPopover.classList.add('hidden');
      const menu = els.contextMenu;
      menu.classList.remove('hidden');
      const x = Math.min(window.innerWidth - menu.offsetWidth - 8, e.clientX);
      const y = Math.min(window.innerHeight - menu.offsetHeight - 8, e.clientY);
      menu.style.left = `${Math.max(8, x)}px`;
      menu.style.top = `${Math.max(8, y)}px`;
    });

    els.contextMenu.addEventListener('click', (e) => {
      const btn = e.target.closest('button[data-ctx]');
      if (!btn) return;
      els.contextMenu.classList.add('hidden');
      switch (btn.dataset.ctx) {
        case 'copy': {
          const sel = window.getSelection()?.toString();
          if (sel) {
            navigator.clipboard.writeText(sel).then(() => showToast('已複製選取文字'));
          } else {
            showToast('請先反白選取要複製的文字');
          }
          break;
        }
        case 'openFile': $('btnOpenFile').click(); break;
        case 'toggleDirection': els.btnDirection.click(); break;
        case 'toggleSpread': els.btnSpreadMode.click(); break;
        case 'quickBg':
          populateBackgroundPopover();
          els.bgPopover.classList.remove('hidden');
          break;
        case 'convertTw':
          els.selConvert.value = 's2tw';
          reloadActiveTabWithOptions({ convertMode: 's2tw' });
          break;
        case 'convertNone':
          els.selConvert.value = 'none';
          reloadActiveTabWithOptions({ convertMode: 'none' });
          break;
        case 'addBookmark': addBookmarkAtCurrentPage(); break;
        case 'jumpPage': openJumpModal(); break;
        case 'toggleAutoFlip': toggleAutoFlip(); break;
        case 'toggleFullscreen': setFullscreen(!isFullscreen); break;
        case 'openSettings': $('btnSettings').click(); break;
        case 'openAbout': $('btnAbout').click(); break;
      }
    });

    // Dismiss popovers & context menu on outside click
    document.addEventListener('click', (e) => {
      if (!els.bgPopover.classList.contains('hidden') && !e.target.closest('#bgPopover') && !e.target.closest('#btnQuickBg')) {
        els.bgPopover.classList.add('hidden');
      }
      if (!els.contextMenu.classList.contains('hidden') && !e.target.closest('#contextMenu')) {
        els.contextMenu.classList.add('hidden');
      }
    });

    // Fullscreen hover reveal for top toolbar & bottom status bar
    document.addEventListener('mousemove', (e) => {
      if (!isFullscreen) return;
      els.topChrome.classList.toggle('fs-reveal', e.clientY <= 52);
      els.statusBar.classList.toggle('fs-reveal', e.clientY >= window.innerHeight - 40);
    });

    // Global Keyboard Shortcuts
    document.addEventListener('keydown', (e) => {
      const inInput = e.target.tagName === 'INPUT' || e.target.tagName === 'TEXTAREA' || e.target.tagName === 'SELECT';

      if (e.key === 'Escape') {
        if (!els.settingsModal.classList.contains('hidden')) { els.settingsModal.classList.add('hidden'); return; }
        if (!els.urlModal.classList.contains('hidden')) { els.urlModal.classList.add('hidden'); return; }
        if (!els.jumpModal.classList.contains('hidden')) { els.jumpModal.classList.add('hidden'); return; }
        if (!els.bgPopover.classList.contains('hidden')) { els.bgPopover.classList.add('hidden'); return; }
        if (!els.contextMenu.classList.contains('hidden')) { els.contextMenu.classList.add('hidden'); return; }
        if (isFullscreen) { setFullscreen(false); return; }
      }

      if ((e.altKey && e.key === 'Enter') || e.key === 'F11') {
        e.preventDefault();
        setFullscreen(!isFullscreen);
        return;
      }

      if (e.ctrlKey) {
        const k = e.key.toLowerCase();
        if (k === 'o') { e.preventDefault(); $('btnOpenFile').click(); return; }
        if (k === 'u') { e.preventDefault(); openUrlModal(); return; }
        if (k === 's') { e.preventDefault(); saveCurrentBookAsText(); return; }
        if (k === 'g') { e.preventDefault(); openJumpModal(); return; }
        if (k === 'd') { e.preventDefault(); addBookmarkAtCurrentPage(); return; }
        if (k === 'f') {
          e.preventDefault();
          if (!settings.sidebarOpen) {
            settings.sidebarOpen = true;
            applyAllVisualSettings();
            setTimeout(() => repaginateActiveTab(), 230);
          }
          document.querySelector('.side-tab[data-panel="search"]').click();
          setTimeout(() => els.inpSearch.focus(), 60);
          return;
        }
        if (e.key === 'ArrowLeft') { e.preventDefault(); openAdjacentFile(-1); return; }
        if (e.key === 'ArrowRight') { e.preventDefault(); openAdjacentFile(1); return; }
      }

      if (inInput) return;

      const modalOpen = !els.settingsModal.classList.contains('hidden')
        || !els.urlModal.classList.contains('hidden')
        || !els.jumpModal.classList.contains('hidden');
      if (modalOpen) return;

      if (e.key === 'PageDown' || e.key === 'ArrowDown' || e.key === ' ') {
        e.preventDefault();
        nextPage();
      } else if (e.key === 'PageUp' || e.key === 'ArrowUp') {
        e.preventDefault();
        prevPage();
      } else if (e.key === 'ArrowLeft') {
        e.preventDefault();
        navigateVisualSide('left');
      } else if (e.key === 'ArrowRight') {
        e.preventDefault();
        navigateVisualSide('right');
      } else if (e.key === 'Home') {
        e.preventDefault();
        goFirstPage();
      } else if (e.key === 'End') {
        e.preventDefault();
        goLastPage();
      }
    });

    // Native File Drag-and-Drop via WebView2 AdditionalObjects
    let dragDepth = 0;
    window.addEventListener('dragenter', (e) => {
      e.preventDefault();
      dragDepth++;
      els.dropOverlay.classList.remove('hidden');
    });
    window.addEventListener('dragover', (e) => {
      e.preventDefault();
    });
    window.addEventListener('dragleave', (e) => {
      e.preventDefault();
      dragDepth = Math.max(0, dragDepth - 1);
      if (dragDepth === 0) els.dropOverlay.classList.add('hidden');
    });
    window.addEventListener('drop', async (e) => {
      e.preventDefault();
      dragDepth = 0;
      els.dropOverlay.classList.add('hidden');
      const files = e.dataTransfer && e.dataTransfer.files ? Array.from(e.dataTransfer.files) : [];
      if (files.length === 0) return;
      try {
        const paths = await hostCallWithFiles('openDroppedFiles', {}, files);
        if (Array.isArray(paths) && paths.length > 0) {
          for (const p of paths) await openLocalFile(p);
        }
      } catch (err) {
        showToast(`拖曳開檔失敗：${err.message}`);
      }
    });

    // Window resize -> debounced repagination keeping exact character offset
    window.addEventListener('resize', () => {
      clearTimeout(resizeTimer);
      resizeTimer = setTimeout(() => repaginateActiveTab(), 120);
    });
  }

  function bindSettingsControls() {
    const bindSetting = (id, key, opts = {}) => {
      const el = $(id);
      const evt = opts.event || 'change';
      el.addEventListener(evt, () => {
        let val;
        if (el.type === 'checkbox') val = el.checked;
        else if (opts.num) val = Number(el.value);
        else val = el.value;
        settings[key] = val;
        applyAllVisualSettings();
        persistSettings();
        if (opts.repaginate) repaginateActiveTab();
      });
    };

    bindSetting('optFontFamily', 'fontFamily', { repaginate: true });
    bindSetting('optFontSize', 'fontSize', { event: 'input', num: true, repaginate: true });
    bindSetting('optTextColor', 'textColor', { event: 'input' });
    bindSetting('optCharSpacing', 'charSpacing', { event: 'input', num: true, repaginate: true });
    bindSetting('optLineHeight', 'lineHeight', { event: 'input', num: true, repaginate: true });
    bindSetting('optBold', 'bold', { repaginate: true });
    bindSetting('optItalic', 'italic', { repaginate: true });
    bindSetting('optAntialias', 'antialias');
    bindSetting('optShadowDir', 'shadowDir');
    bindSetting('optShadowColor', 'shadowColor', { event: 'input' });
    bindSetting('optStrokeWidth', 'strokeWidth', { num: true });
    bindSetting('optStrokeColor', 'strokeColor', { event: 'input' });

    bindSetting('optDirection', 'direction', { repaginate: true });
    bindSetting('optSpreadMode', 'spreadMode', { repaginate: true });
    bindSetting('optPadY', 'padY', { event: 'input', num: true, repaginate: true });
    bindSetting('optPadX', 'padX', { event: 'input', num: true, repaginate: true });
    bindSetting('optBgMode', 'bgMode');
    bindSetting('optBgSoften', 'bgSoften', { event: 'input', num: true });
    bindSetting('optSpineGradient', 'spineGradient');
    bindSetting('optPageBorder', 'pageBorder');
    bindSetting('optShowPageNum', 'showPageNum');
    bindSetting('optRandomBg', 'randomBg');

    $('btnUseSolidColor').addEventListener('click', () => {
      settings.bgType = 'color';
      settings.bgColor = $('optBgColor').value;
      settings.chromeDark = isColorDark(settings.bgColor);
      applyAllVisualSettings();
      populateBackgroundPopover();
      persistSettings();
    });

    bindSetting('optFlipAnim', 'flipAnim');
    bindSetting('optAnimSpeed', 'animSpeed', { event: 'input', num: true });
    bindSetting('optAutoFlipSec', 'autoFlipSec', { event: 'input', num: true });

    bindSetting('optClickFlip', 'clickFlip');
    bindSetting('optWheelFlip', 'wheelFlip');
    bindSetting('optRememberPos', 'rememberPos');
    bindSetting('optAutoReflow', 'autoReflow');
    bindSetting('optAutoConvert', 'autoConvert');
    bindSetting('optTwPhrases', 'useTwPhrases');

    $('btnResetDefaults').addEventListener('click', () => {
      const keepBg = backgrounds.find(b => b.name.includes('宣紙') || b.name.includes('信紙')) || backgrounds[0];
      settings = {
        ...DEFAULT_SETTINGS,
        bgType: keepBg ? 'image' : 'color',
        bgImageUrl: keepBg ? keepBg.url : ''
      };
      applyAllVisualSettings();
      populateBackgroundPopover();
      persistSettings();
      repaginateActiveTab();
      showToast('已恢復預設設定');
    });
  }

  function isColorDark(hex) {
    const m = /^#?([a-f\d]{2})([a-f\d]{2})([a-f\d]{2})$/i.exec(hex);
    if (!m) return false;
    const lum = 0.299 * parseInt(m[1], 16) + 0.587 * parseInt(m[2], 16) + 0.114 * parseInt(m[3], 16);
    return lum < 110;
  }

  // Boot!
  document.addEventListener('DOMContentLoaded', init);
})();
