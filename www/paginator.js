// High-speed Chinese Book Paginator (Vertical RTL & Horizontal LTR)
// Computes exact line breaks, kinsoku rules, chapter page mapping, and character offsets.

const NO_LINE_START = new Set(
  '，。、；：？！）」』》〉】〕｝》”’…—～·.,;:!?)]}'
);
const NO_LINE_END = new Set(
  '（「『《〈【〔｛“‘([{'
);

class BookPaginator {
  constructor() {
    this.canvas = document.createElement('canvas');
    this.ctx = this.canvas.getContext('2d');
    this.widthCache = new Map();
    this.cacheKey = '';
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
      (code >= 0xF900 && code <= 0xFAFF) ||
      (code >= 0xFE10 && code <= 0xFE6F) ||
      (code >= 0xFF00 && code <= 0xFF60) ||
      (code >= 0xFFE0 && code <= 0xFFE6) ||
      (code >= 0x3000 && code <= 0x303F) ||
      (code >= 0x20000 && code <= 0x2FA1F)
    );
  }

  _measureAdvance(ch, fontSize, charSpacing, isVertical) {
    const code = ch.charCodeAt(0);
    if (isVertical && this._isFullWidth(code)) {
      return fontSize + charSpacing;
    }
    let w = this.widthCache.get(ch);
    if (w === undefined) {
      w = this.ctx.measureText(ch).width;
      // Fallback safety for certain CJK punctuation in proportional fonts
      if (this._isFullWidth(code) && w < fontSize * 0.85) {
        w = fontSize;
      }
      this.widthCache.set(ch, w);
    }
    return w + charSpacing;
  }

  /**
   * Paginates book.blocks for a single page viewport of (pageW x pageH).
   * @param {Object} book - BookDocument from host
   * @param {Object} opts - layout options
   */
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
    const usableW = Math.max(120, pageWidth - padX * 2);
    const usableH = Math.max(120, pageHeight - padY * 2);

    const linePitch = Math.max(fontSize + 4, Math.round(fontSize * lineHeight));
    const linesPerPage = isVertical
      ? Math.max(1, Math.floor((usableW + (linePitch - fontSize) * 0.35) / linePitch))
      : Math.max(1, Math.floor((usableH + (linePitch - fontSize) * 0.35) / linePitch));

    // Slight safety margin so HarfBuzz never clips the final glyph
    const maxLineExtent = isVertical
      ? Math.max(fontSize * 3, usableH - 6)
      : Math.max(fontSize * 4, usableW - 6);

    const weight = bold ? '700' : '400';
    const style = italic ? 'italic' : 'normal';
    const bodyFontSpec = `${style} ${weight} ${fontSize}px "${fontFamily}", "DFKai-SB", "Microsoft JhengHei", serif`;
    const headFontSize = Math.round(fontSize * 1.12);
    const headFontSpec = `${style} 700 ${headFontSize}px "${fontFamily}", "DFKai-SB", "Microsoft JhengHei", serif`;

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

      if (block.type === 'image' && block.imageData) {
        flushPage();
        blockToPage[bi] = pages.length;
        pages.push({
          index: pages.length,
          isImagePage: true,
          imageData: block.imageData,
          lines: [],
          startChar: runningCharOffset,
          endChar: runningCharOffset,
          firstBlockIndex: bi
        });
        continue;
      }

      const rawText = block.text || '';
      if (rawText.length === 0) {
        blockToPage[bi] = pages.length;
        continue;
      }

      const isHeading = block.type === 'heading';
      const effFontSize = isHeading ? headFontSize : fontSize;
      this._configureFont(isHeading ? headFontSpec : bodyFontSpec);

      // Give chapter headings breathing space (blank separator if mid-page, or start cleanly)
      if (isHeading && currentLines.length > 0) {
        if (currentLines.length >= linesPerPage - 2) {
          flushPage();
        } else {
          pushLine({
            text: '',
            isHeading: false,
            isBlank: true,
            blockIndex: bi,
            charStart: runningCharOffset,
            charEnd: runningCharOffset
          });
        }
      }

      blockToPage[bi] = pages.length;

      // Natural two-em Chinese paragraph indentation for narrative paragraphs
      let displayText = rawText;
      let indentOffset = 0;
      if (!isHeading && !rawText.startsWith('　') && !rawText.startsWith('• ') && !rawText.startsWith('──')) {
        displayText = '　　' + rawText;
        indentOffset = 2;
      }

      // Break displayText into lines using fast cached glyph metrics + kinsoku
      const len = displayText.length;
      let pos = 0;
      while (pos < len) {
        let extent = 0;
        let end = pos;

        while (end < len) {
          const ch = displayText[end];
          const adv = this._measureAdvance(ch, effFontSize, charSpacing, isVertical);
          if (extent + adv > maxLineExtent && end > pos) {
            break;
          }
          extent += adv;
          end++;
        }

        // Kinsoku adjustments (only if not at the very end of the block)
        if (end < len && end - pos > 2) {
          const nextCh = displayText[end];
          const lastCh = displayText[end - 1];

          // Avoid line-start punctuation
          if (NO_LINE_START.has(nextCh)) {
            const nextAdv = this._measureAdvance(nextCh, effFontSize, charSpacing, isVertical);
            if (extent + nextAdv <= maxLineExtent + effFontSize * 0.45) {
              end++;
            } else if (end - pos > 3 && !NO_LINE_END.has(displayText[end - 2])) {
              end--;
            }
          } else if (NO_LINE_END.has(lastCh) && end - pos > 2) {
            // Avoid orphan opening bracket at end of line
            end--;
          } else if (!isVertical && /[A-Za-z0-9]/.test(nextCh) && /[A-Za-z0-9]/.test(lastCh)) {
            // Avoid splitting short ASCII words in horizontal mode
            let back = end - 1;
            while (back > pos && /[A-Za-z0-9]/.test(displayText[back - 1]) && end - back < 14) {
              back--;
            }
            if (back > pos && displayText[back - 1] === ' ') {
              end = back;
            }
          }
        }

        const slice = displayText.slice(pos, end);
        const origStart = runningCharOffset + Math.max(0, pos - indentOffset);
        const origEnd = runningCharOffset + Math.max(0, end - indentOffset);

        pushLine({
          text: slice,
          isHeading,
          isBlank: false,
          blockIndex: bi,
          charStart: origStart,
          charEnd: origEnd
        });

        pos = end;
      }

      // Add a blank separator line after heading if room remains on page
      if (isHeading && currentLines.length > 0 && currentLines.length < linesPerPage) {
        pushLine({
          text: '',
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

    // Ensure at least 1 empty page if file was empty
    if (pages.length === 0) {
      pages.push({
        index: 0,
        lines: [{ text: '（此檔案無文字內容）', isHeading: false, isBlank: false, blockIndex: 0, charStart: 0, charEnd: 0 }],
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

  /**
   * Binary search page index for a given global character offset.
   */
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
