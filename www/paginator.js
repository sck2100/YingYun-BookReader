// High-speed Chinese Book Paginator (Vertical RTL & Horizontal LTR)
// Supports rich semantic blocks (heading L1-L4, paragraph, quote, code, list, table, divider, image)
// and per-character inline styles (bold, italic, inline-code, strikethrough) that survive line/page wraps.

const NO_LINE_START = new Set(
  '，。、；：？！）」』》〉】〕｝》”’…—～·.,;:!?)]}'
);
const NO_LINE_END = new Set(
  '（「『《〈【〔｛“‘([{'
);

// Bitmask flags for inline character styling
const STYLE_BOLD = 1;
const STYLE_ITALIC = 2;
const STYLE_CODE = 4;
const STYLE_STRIKE = 8;

class BookPaginator {
  constructor() {
    this.canvas = document.createElement('canvas');
    this.ctx = this.canvas.getContext('2d');
    this.widthCache = new Map();
    this.cacheKey = '';
    this.thaiSegmenter = (typeof Intl !== 'undefined' && typeof Intl.Segmenter === 'function')
      ? new Intl.Segmenter('th', { granularity: 'word' })
      : null;
  }

  _configureFont(fontSpec) {
    if (this.cacheKey !== fontSpec) {
      this.ctx.font = fontSpec;
      this.widthCache.clear();
      this.cacheKey = fontSpec;
    }
  }

  _isFullWidth(code) {
    return (
      (code >= 0x2E80 && code <= 0x9FFF) ||
      (code >= 0xAC00 && code <= 0xD7AF) ||
      (code >= 0xF900 && code <= 0xFAFF) ||
      (code >= 0xFE10 && code <= 0xFE6F) ||
      (code >= 0xFF00 && code <= 0xFF60) ||
      (code >= 0xFFE0 && code <= 0xFFE6) ||
      (code >= 0x3000 && code <= 0x303F) ||
      (code >= 0x20000 && code <= 0x2FA1F)
    );
  }

  _hasRtlScript(str) {
    return /[\u0600-\u06FF\u0750-\u077F\u08A0-\u08FF\uFB50-\uFDFF\uFE70-\uFEFF]/.test(str);
  }

  _hasCjk(str) {
    return /[\u3040-\u30FF\u4E00-\u9FFF]/.test(str);
  }

  _hasThai(str) {
    return /[\u0E00-\u0E7F]/.test(str);
  }

  _isWordChar(ch) {
    if (!ch) return false;
    if (this._isFullWidth(ch.charCodeAt(0))) return false;
    return /[\p{L}\p{N}]/u.test(ch);
  }

  _measureAdvance(ch, fontSize, charSpacing, isVertical) {
    const code = ch.charCodeAt(0);
    if (isVertical && this._isFullWidth(code)) {
      return fontSize + charSpacing;
    }
    let w = this.widthCache.get(ch);
    if (w === undefined) {
      w = this.ctx.measureText(ch).width;
      if (this._isFullWidth(code) && w < fontSize * 0.85) {
        w = fontSize;
      }
      this.widthCache.set(ch, w);
    }
    return w + charSpacing;
  }

  /**
   * Parses lightweight Markdown inline syntax (**bold**, *italic*, `code`, ~~strike~~)
   * into { plain, styles: Uint8Array } with 1:1 character alignment.
   */
  _parseRichInline(richText, fallbackPlain) {
    if (!richText) {
      return { plain: fallbackPlain || '', styles: null };
    }
    const chars = [];
    const flags = [];
    let i = 0;
    const n = richText.length;

    const pushRun = (str, mask) => {
      for (let k = 0; k < str.length; k++) {
        chars.push(str[k]);
        flags.push(mask);
      }
    };

    while (i < n) {
      // Inline code: `...`
      if (richText[i] === '`') {
        const end = richText.indexOf('`', i + 1);
        if (end > i + 1) {
          pushRun(richText.slice(i + 1, end), STYLE_CODE);
          i = end + 1;
          continue;
        }
      }
      // Bold: **...**
      if (richText[i] === '*' && richText[i + 1] === '*') {
        const end = richText.indexOf('**', i + 2);
        if (end > i + 2) {
          const inner = richText.slice(i + 2, end);
          // Support inline code nested inside bold (e.g. **`PDF`**)
          if (inner.includes('`')) {
            const sub = this._parseRichInline(inner, inner);
            for (let k = 0; k < sub.plain.length; k++) {
              chars.push(sub.plain[k]);
              flags.push((sub.styles ? sub.styles[k] : 0) | STYLE_BOLD);
            }
          } else {
            pushRun(inner, STYLE_BOLD);
          }
          i = end + 2;
          continue;
        }
      }
      // Strikethrough: ~~...~~
      if (richText[i] === '~' && richText[i + 1] === '~') {
        const end = richText.indexOf('~~', i + 2);
        if (end > i + 2) {
          pushRun(richText.slice(i + 2, end), STYLE_STRIKE);
          i = end + 2;
          continue;
        }
      }
      // Italic: *...*
      if (richText[i] === '*' && richText[i + 1] !== '*') {
        const end = richText.indexOf('*', i + 1);
        if (end > i + 1 && richText[end + 1] !== '*') {
          pushRun(richText.slice(i + 1, end), STYLE_ITALIC);
          i = end + 1;
          continue;
        }
      }
      chars.push(richText[i]);
      flags.push(0);
      i++;
    }

    return { plain: chars.join(''), styles: new Uint8Array(flags) };
  }

  _headingFontSize(baseSize, level) {
    switch (level) {
      case 1: return Math.round(baseSize * 1.24);
      case 2: return Math.round(baseSize * 1.14);
      case 3: return Math.round(baseSize * 1.07);
      default: return Math.round(baseSize * 1.02);
    }
  }

  paginate(book, opts) {
    const {
      pageWidth,
      pageHeight,
      padX,
      padY,
      fontFamily,
      fontSize,
      bold,
      italic,
      charSpacing,
      lineHeight,
      direction // 'vertical' | 'horizontal'
    } = opts;

    const isVertical = direction === 'vertical';
    const isHorizontalRtl = direction === 'horizontal-rtl';
    const usableW = Math.max(120, pageWidth - padX * 2);
    const usableH = Math.max(120, pageHeight - padY * 2);

    const linePitch = Math.max(fontSize + 4, Math.round(fontSize * lineHeight));
    const linesPerPage = isVertical
      ? Math.max(1, Math.floor((usableW + (linePitch - fontSize) * 0.35) / linePitch))
      : Math.max(1, Math.floor((usableH + (linePitch - fontSize) * 0.35) / linePitch));

    const maxLineExtent = isVertical
      ? Math.max(fontSize * 3, usableH - 6)
      : Math.max(fontSize * 4, usableW - 6);

    const weight = bold ? '700' : '400';
    const style = italic ? 'italic' : 'normal';
    const bodyFontSpec = `${style} ${weight} ${fontSize}px "${fontFamily}", "DFKai-SB", "Microsoft JhengHei", serif`;
    const codeFontSize = Math.max(12, Math.round(fontSize * 0.84));
    const codeFontSpec = `normal 400 ${codeFontSize}px Consolas, "Cascadia Mono", "Microsoft JhengHei", monospace`;
    const quoteFontSize = Math.max(13, Math.round(fontSize * 0.96));
    const quoteFontSpec = `${style} ${weight} ${quoteFontSize}px "${fontFamily}", "DFKai-SB", "Microsoft JhengHei", serif`;
    const tableFontSize = Math.max(13, Math.round(fontSize * 0.92));
    const tableFontSpec = `${style} ${weight} ${tableFontSize}px "${fontFamily}", "DFKai-SB", "Microsoft JhengHei", serif`;

    const pages = [];
    const blockToPage = new Array(book.blocks.length).fill(0);

    let currentLines = [];
    let currentStartChar = 0;
    let runningCharOffset = 0;

    const flushPage = () => {
      if (currentLines.length === 0) return;
      const lastLine = currentLines[currentLines.length - 1];
      pages.push({
        index: pages.length,
        lines: currentLines,
        startChar: currentStartChar,
        endChar: lastLine.charEnd,
        firstBlockIndex: currentLines[0].blockIndex
      });
      currentLines = [];
    };

    const pushLine = (lineObj) => {
      if (currentLines.length === 0) {
        currentStartChar = lineObj.charStart;
      }
      currentLines.push(lineObj);
      if (currentLines.length >= linesPerPage) {
        flushPage();
      }
    };

    for (let bi = 0; bi < book.blocks.length; bi++) {
      const block = book.blocks[bi];
      const bType = block.type || 'paragraph';

      if (bType === 'image' && block.imageData) {
        flushPage();
        blockToPage[bi] = pages.length;
        pages.push({
          index: pages.length,
          isImagePage: true,
          imageData: block.imageData,
          caption: block.text || '',
          lines: [],
          startChar: runningCharOffset,
          endChar: runningCharOffset,
          firstBlockIndex: bi
        });
        continue;
      }

      if (bType === 'divider') {
        blockToPage[bi] = pages.length;
        pushLine({
          text: '',
          styles: null,
          blockType: 'divider',
          isHeading: false,
          isBlank: false,
          isDivider: true,
          blockIndex: bi,
          charStart: runningCharOffset,
          charEnd: runningCharOffset
        });
        continue;
      }

      const parsedInline = this._parseRichInline(block.richText, block.text || '');
      const rawText = parsedInline.plain;
      const rawStyles = parsedInline.styles;

      if (rawText.length === 0) {
        blockToPage[bi] = pages.length;
        continue;
      }

      const isHeading = bType === 'heading';
      const isCode = bType === 'code';
      const isQuote = bType === 'quote';
      const isList = bType === 'list';
      const isTable = bType === 'table';
      const headingLevel = isHeading ? Math.max(1, Math.min(4, block.level || 1)) : 0;

      // Choose effective font spec & width budget per block type
      let effFontSize = fontSize;
      let effCharSpacing = charSpacing;
      let effMaxExtent = maxLineExtent;

      if (isHeading) {
        effFontSize = this._headingFontSize(fontSize, headingLevel);
        this._configureFont(`${style} 700 ${effFontSize}px "${fontFamily}", "DFKai-SB", "Microsoft JhengHei", serif`);
      } else if (isCode) {
        effFontSize = codeFontSize;
        effCharSpacing = 0;
        effMaxExtent = Math.max(fontSize * 3, maxLineExtent - 22);
        this._configureFont(codeFontSpec);
      } else if (isQuote) {
        effFontSize = quoteFontSize;
        effMaxExtent = Math.max(fontSize * 3, maxLineExtent - 22);
        this._configureFont(quoteFontSpec);
      } else if (isTable) {
        effFontSize = tableFontSize;
        effMaxExtent = Math.max(fontSize * 3, maxLineExtent - 16);
        this._configureFont(tableFontSpec);
      } else {
        this._configureFont(bodyFontSpec);
      }

      // Add subtle breathing space before headings
      if (isHeading && currentLines.length > 0) {
        if (currentLines.length >= linesPerPage - 2) {
          flushPage();
        } else if (!currentLines[currentLines.length - 1].isBlank) {
          pushLine({
            text: '',
            styles: null,
            blockType: 'blank',
            isHeading: false,
            isBlank: true,
            blockIndex: bi,
            charStart: runningCharOffset,
            charEnd: runningCharOffset
          });
        }
      }

      blockToPage[bi] = pages.length;

      // Build display prefix (indent or list marker) & matching style array
      let prefix = '';
      let continuationPrefix = '';

      if (bType === 'paragraph') {
        if (!isHorizontalRtl && this._hasCjk(rawText) && !rawText.startsWith('　') && !rawText.startsWith('• ') && !rawText.startsWith('──')) {
          prefix = '　　';
        }
      } else if (isList) {
        const nest = isHorizontalRtl ? '  '.repeat(Math.max(0, Math.min(3, block.level || 0))) : '　'.repeat(Math.max(0, Math.min(3, block.level || 0)));
        const marker = block.meta || '•';
        prefix = `${nest}${marker} `;
        continuationPrefix = isHorizontalRtl ? `${nest}  ` : `${nest}　`;
      }

      const isRtlBlock = isHorizontalRtl || (!isVertical && this._hasRtlScript(rawText));

      // Word-level connected-script wrapping for Persian / Arabic RTL text
      // Measure using the exact RTL font stack rendered by CSS (.h-line.is-rtl-line) so zero glyphs clip
      if (!isVertical && isRtlBlock && !isCode) {
        const rtlWeight = (isHeading || bold) ? '700' : '400';
        this._configureFont(`${style} ${rtlWeight} ${effFontSize}px "Vazirmatn", "Segoe UI", "Tahoma", "Arial", sans-serif`);
        const rtlMaxExtent = Math.max(fontSize * 3, effMaxExtent - 10);
        const tokens = rawText.match(/\S+|\s+/g) || [rawText];
        let lineText = '';
        let lineStartOrig = 0;
        let curOrigPos = 0;
        let lineIdxInBlock = 0;

        const emitRtlLine = (txt, origStart, origEnd) => {
          const linePrefix = lineIdxInBlock === 0 ? prefix : continuationPrefix;
          const full = linePrefix + txt;
          let lineStyles = null;
          if (rawStyles) {
            lineStyles = new Uint8Array(full.length);
            for (let k = 0; k < Math.min(txt.length, rawStyles.length - origStart); k++) {
              lineStyles[linePrefix.length + k] = rawStyles[origStart + k];
            }
          }
          pushLine({
            text: full,
            styles: lineStyles,
            blockType: bType,
            headingLevel,
            isHeading,
            isBlank: false,
            isDivider: false,
            isRtlLine: true,
            isTableHeader: isTable && block.meta === 'header',
            meta: lineIdxInBlock === 0 ? (block.meta || null) : null,
            effFontSize,
            blockIndex: bi,
            charStart: runningCharOffset + origStart,
            charEnd: runningCharOffset + origEnd
          });
          lineIdxInBlock++;
        };

        for (let ti = 0; ti < tokens.length; ti++) {
          const tok = tokens[ti];
          const tokStart = curOrigPos;
          curOrigPos += tok.length;

          // Skip leading whitespace at the start of a wrapped line
          if (lineText.length === 0 && /^\s+$/.test(tok)) {
            lineStartOrig = curOrigPos;
            continue;
          }

          const linePrefix = lineIdxInBlock === 0 ? prefix : continuationPrefix;
          const candidate = lineText + tok;
          const w = this.ctx.measureText(linePrefix + candidate).width;
          if (w > rtlMaxExtent && lineText.length > 0) {
            const trimmedEnd = lineText.replace(/\s+$/, '');
            emitRtlLine(trimmedEnd, lineStartOrig, lineStartOrig + trimmedEnd.length);
            lineText = /^\s+$/.test(tok) ? '' : tok;
            lineStartOrig = /^\s+$/.test(tok) ? curOrigPos : tokStart;
          } else {
            if (lineText.length === 0) lineStartOrig = tokStart;
            lineText = candidate;
          }
        }
        if (lineText.trim().length > 0) {
          const trimmedEnd = lineText.replace(/\s+$/, '');
          emitRtlLine(trimmedEnd, lineStartOrig, lineStartOrig + trimmedEnd.length);
        }

        if (isHeading && headingLevel <= 2 && currentLines.length > 0 && currentLines.length < linesPerPage) {
          pushLine({
            text: '',
            styles: null,
            blockType: 'blank',
            isHeading: false,
            isBlank: true,
            blockIndex: bi,
            charStart: runningCharOffset + rawText.length,
            charEnd: runningCharOffset + rawText.length
          });
        }
        runningCharOffset += rawText.length;
        continue;
      }

      // Word-segmented wrapping for Thai script (no spaces between words + combining tone/vowel marks)
      if (!isVertical && !isRtlBlock && !isCode && this._hasThai(rawText) && this.thaiSegmenter) {
        const thaiWeight = (isHeading || bold) ? '700' : '400';
        this._configureFont(`${style} ${thaiWeight} ${effFontSize}px "Leelawadee UI", "Tahoma", "Segoe UI", sans-serif`);
        const thaiMaxExtent = Math.max(fontSize * 3, effMaxExtent - 8);
        const segments = Array.from(this.thaiSegmenter.segment(rawText));
        let lineText = '';
        let lineStartOrig = 0;
        let lineIdxInBlock = 0;

        const emitThaiLine = (txt, origStart, origEnd) => {
          const linePrefix = lineIdxInBlock === 0 ? prefix : continuationPrefix;
          const full = linePrefix + txt;
          let lineStyles = null;
          if (rawStyles) {
            lineStyles = new Uint8Array(full.length);
            for (let k = 0; k < Math.min(txt.length, rawStyles.length - origStart); k++) {
              lineStyles[linePrefix.length + k] = rawStyles[origStart + k];
            }
          }
          pushLine({
            text: full,
            styles: lineStyles,
            blockType: bType,
            headingLevel,
            isHeading,
            isBlank: false,
            isDivider: false,
            isThaiLine: true,
            isTableHeader: isTable && block.meta === 'header',
            meta: lineIdxInBlock === 0 ? (block.meta || null) : null,
            effFontSize,
            blockIndex: bi,
            charStart: runningCharOffset + origStart,
            charEnd: runningCharOffset + origEnd
          });
          lineIdxInBlock++;
        };

        for (let si = 0; si < segments.length; si++) {
          const seg = segments[si];
          const tok = seg.segment;
          const tokStart = seg.index;
          const tokEnd = tokStart + tok.length;

          if (lineText.length === 0 && /^[ \t]+$/.test(tok)) {
            lineStartOrig = tokEnd;
            continue;
          }

          const linePrefix = lineIdxInBlock === 0 ? prefix : continuationPrefix;
          const candidate = lineText + tok;
          const w = this.ctx.measureText(linePrefix + candidate).width;
          if (w > thaiMaxExtent && lineText.length > 0) {
            const trimmedEnd = lineText.replace(/[ \t]+$/, '');
            emitThaiLine(trimmedEnd, lineStartOrig, lineStartOrig + trimmedEnd.length);
            if (/^[ \t]+$/.test(tok)) {
              lineText = '';
              lineStartOrig = tokEnd;
            } else {
              lineText = tok;
              lineStartOrig = tokStart;
            }
          } else {
            if (lineText.length === 0) lineStartOrig = tokStart;
            lineText = candidate;
          }
        }
        if (lineText.trim().length > 0) {
          const trimmedEnd = lineText.replace(/[ \t]+$/, '');
          emitThaiLine(trimmedEnd, lineStartOrig, lineStartOrig + trimmedEnd.length);
        }

        if (isHeading && headingLevel <= 2 && currentLines.length > 0 && currentLines.length < linesPerPage) {
          pushLine({
            text: '',
            styles: null,
            blockType: 'blank',
            isHeading: false,
            isBlank: true,
            blockIndex: bi,
            charStart: runningCharOffset + rawText.length,
            charEnd: runningCharOffset + rawText.length
          });
        }
        runningCharOffset += rawText.length;
        continue;
      }

      // Break rawText into lines cleanly (CJK / Latin / Cyrillic / French / Korean)
      const len = rawText.length;
      let pos = 0;
      let lineIdxInBlock = 0;

      while (pos < len) {
        const linePrefix = lineIdxInBlock === 0 ? prefix : continuationPrefix;
        let extent = 0;
        for (let k = 0; k < linePrefix.length; k++) {
          extent += this._measureAdvance(linePrefix[k], effFontSize, effCharSpacing, isVertical);
        }

        let end = pos;
        while (end < len) {
          const ch = rawText[end];
          const adv = this._measureAdvance(ch, effFontSize, effCharSpacing, isVertical);
          if (extent + adv > effMaxExtent && end > pos) {
            break;
          }
          extent += adv;
          end++;
        }

        // Kinsoku adjustments (skip for code blocks)
        if (!isCode && end < len && end - pos > 2) {
          const nextCh = rawText[end];
          const lastCh = rawText[end - 1];

          if (NO_LINE_START.has(nextCh)) {
            const nextAdv = this._measureAdvance(nextCh, effFontSize, effCharSpacing, isVertical);
            if (extent + nextAdv <= effMaxExtent + effFontSize * 0.45) {
              end++;
            } else if (end - pos > 3 && !NO_LINE_END.has(rawText[end - 2])) {
              end--;
            }
          } else if (NO_LINE_END.has(lastCh) && end - pos > 2) {
            end--;
          } else if (!isVertical && this._isWordChar(nextCh) && this._isWordChar(lastCh)) {
            let back = end - 1;
            while (back > pos && this._isWordChar(rawText[back - 1]) && end - back < 24) {
              back--;
            }
            if (back > pos && (rawText[back - 1] === ' ' || rawText[back - 1] === '\u00A0' || rawText[back - 1] === '-')) {
              end = back;
            }
          }
        }

        const slice = linePrefix + rawText.slice(pos, end);
        let lineStyles = null;
        if (rawStyles) {
          lineStyles = new Uint8Array(slice.length);
          for (let k = 0; k < end - pos; k++) {
            lineStyles[linePrefix.length + k] = rawStyles[pos + k];
          }
        }

        pushLine({
          text: slice,
          styles: lineStyles,
          blockType: bType,
          headingLevel,
          isHeading,
          isBlank: false,
          isDivider: false,
          isTableHeader: isTable && block.meta === 'header',
          meta: lineIdxInBlock === 0 ? (block.meta || null) : null,
          effFontSize,
          blockIndex: bi,
          charStart: runningCharOffset + pos,
          charEnd: runningCharOffset + end
        });

        pos = end;
        if (!isVertical && !isCode) {
          while (pos < len && rawText[pos] === ' ') pos++;
        }
        lineIdxInBlock++;
      }

      // Add a blank separator line after H1/H2 headings if room remains
      if (isHeading && headingLevel <= 2 && currentLines.length > 0 && currentLines.length < linesPerPage) {
        pushLine({
          text: '',
          styles: null,
          blockType: 'blank',
          isHeading: false,
          isBlank: true,
          blockIndex: bi,
          charStart: runningCharOffset + rawText.length,
          charEnd: runningCharOffset + rawText.length
        });
      }

      runningCharOffset += rawText.length;
    }

    flushPage();

    if (pages.length === 0) {
      pages.push({
        index: 0,
        lines: [{ text: '（此檔案無文字內容）', styles: null, blockType: 'paragraph', isHeading: false, isBlank: false, blockIndex: 0, charStart: 0, charEnd: 0 }],
        startChar: 0,
        endChar: 0,
        firstBlockIndex: 0
      });
    }

    return {
      pages,
      blockToPage,
      totalChars: runningCharOffset,
      linePitch,
      linesPerPage
    };
  }

  findPageByCharOffset(pages, charOffset) {
    if (!pages || pages.length === 0) return 0;
    let lo = 0;
    let hi = pages.length - 1;
    while (lo <= hi) {
      const mid = (lo + hi) >> 1;
      const p = pages[mid];
      if (charOffset < p.startChar) {
        hi = mid - 1;
      } else if (charOffset > p.endChar && mid < pages.length - 1) {
        lo = mid + 1;
      } else {
        return mid;
      }
    }
    return Math.max(0, Math.min(pages.length - 1, lo));
  }
}

window.BookPaginator = BookPaginator;
