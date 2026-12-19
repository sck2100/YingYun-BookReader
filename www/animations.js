// Six Classic BookReader Page-Flip Animations (60fps Web Animations API)
// BookFlip (3D), AlphaBlend, SlideClear, BarClear, LineClear, StripsClear

class PageFlipAnimator {
  constructor(overlayEl, bookSurfaceEl, spreadEl) {
    this.overlayEl = overlayEl;
    this.bookSurfaceEl = bookSurfaceEl;
    this.spreadEl = spreadEl;
    this.activeAnims = [];
  }

  cancel() {
    for (const anim of this.activeAnims) {
      try { anim.cancel(); } catch (_) {}
    }
    this.activeAnims = [];
    this.overlayEl.innerHTML = '';
  }

  /**
   * Captures the current spread visual snapshot BEFORE DOM is replaced by the next spread.
   */
  captureSnapshot() {
    const snap = document.createElement('div');
    snap.className = 'anim-snapshot';

    // Clone current background + opacity mask + spine + spread
    const bgClone = document.getElementById('bgLayer').cloneNode(true);
    bgClone.removeAttribute('id');
    const maskClone = document.getElementById('bgOpacityMask').cloneNode(true);
    maskClone.removeAttribute('id');
    const spineClone = document.getElementById('spineGradient').cloneNode(true);
    spineClone.removeAttribute('id');
    const spreadClone = this.spreadEl.cloneNode(true);
    spreadClone.removeAttribute('id');
    spreadClone.querySelectorAll('[id]').forEach(el => el.removeAttribute('id'));

    // Mirror page border & page number classes from bookSurface
    snap.style.backgroundColor = getComputedStyle(this.bookSurfaceEl).backgroundColor;
    if (this.bookSurfaceEl.classList.contains('show-page-border')) {
      snap.classList.add('show-page-border');
    }
    if (this.bookSurfaceEl.classList.contains('hide-page-num')) {
      snap.classList.add('hide-page-num');
    }

    snap.appendChild(bgClone);
    snap.appendChild(maskClone);
    snap.appendChild(spineClone);
    snap.appendChild(spreadClone);
    return snap;
  }

  /**
   * Plays transition from oldSnapshot to the already-rendered new spread underneath.
   * @param {HTMLElement} oldSnap
   * @param {Object} opts - { type, duration, forward, isVertical, isDouble }
   */
  play(oldSnap, opts) {
    this.cancel();
    const { type, duration, forward, isVertical, isRtlBook, isDouble } = opts;
    if (!oldSnap || type === 'none' || duration <= 0) return;

    // Physical reading direction:
    // Vertical CJK (RTL) & Persian/Arabic Horizontal-RTL: advancing forward turns LEFT page toward RIGHT.
    // Horizontal LTR (English/Korean/etc.): advancing forward turns RIGHT page toward LEFT.
    const rtlBook = isRtlBook !== undefined ? isRtlBook : isVertical;
    const turnLeftToRight = rtlBook ? forward : !forward;

    switch (type) {
      case 'bookflip':
        this._playBookFlip(oldSnap, duration, turnLeftToRight, isDouble);
        break;
      case 'alphablend':
        this._playAlphaBlend(oldSnap, duration);
        break;
      case 'slideclear':
        this._playSlideClear(oldSnap, duration, turnLeftToRight);
        break;
      case 'barclear':
        this._playBarClear(oldSnap, duration, turnLeftToRight);
        break;
      case 'lineclear':
        this._playLineClear(oldSnap, duration, turnLeftToRight);
        break;
      case 'stripsclear':
        this._playStripsClear(oldSnap, duration, turnLeftToRight);
        break;
      default:
        break;
    }
  }

  _track(anim, onDone) {
    this.activeAnims.push(anim);
    anim.onfinish = () => {
      if (onDone) onDone();
    };
  }

  // 1. Classic 3D Book Page Flip around center spine
  _playBookFlip(oldSnap, duration, turnLeftToRight, isDouble) {
    if (!isDouble) {
      // Single page 3D swing from spine edge
      oldSnap.style.transformOrigin = turnLeftToRight ? 'right center' : 'left center';
      const shadow = document.createElement('div');
      shadow.className = 'anim-leaf-shadow';
      oldSnap.appendChild(shadow);
      this.overlayEl.appendChild(oldSnap);

      const endAngle = turnLeftToRight ? 'rotateY(96deg)' : 'rotateY(-96deg)';
      const a1 = oldSnap.animate(
        [
          { transform: 'rotateY(0deg)', opacity: 1 },
          { transform: endAngle, opacity: 0.2 }
        ],
        { duration, easing: 'cubic-bezier(0.32, 0.08, 0.24, 1)', fill: 'forwards' }
      );
      const a2 = shadow.animate(
        [
          { background: 'rgba(0,0,0,0)' },
          { background: 'rgba(22,14,6,0.28)' }
        ],
        { duration, easing: 'ease-in', fill: 'forwards' }
      );
      this._track(a2);
      this._track(a1, () => this.cancel());
      return;
    }

    // Dual-page authentic 3D leaf turn:
    // Keep the turning half of the old spread on top while it rotates 180° across the center spine,
    // revealing the new spread underneath on that side, and then the incoming half settles cleanly!
    const leaf = document.createElement('div');
    leaf.className = 'anim-leaf';

    // Turning side: if turning Left-to-Right, lift the LEFT half and hinge on its RIGHT edge (center spine).
    // If turning Right-to-Left, lift the RIGHT half and hinge on its LEFT edge (center spine).
    if (turnLeftToRight) {
      leaf.style.left = '0';
      leaf.style.transformOrigin = 'right center';
      oldSnap.style.width = '200%';
      oldSnap.style.left = '0';
    } else {
      leaf.style.left = '50%';
      leaf.style.transformOrigin = 'left center';
      oldSnap.style.width = '200%';
      oldSnap.style.left = '-100%';
    }

    const leafShadow = document.createElement('div');
    leafShadow.className = 'anim-leaf-shadow';
    leaf.appendChild(oldSnap);
    leaf.appendChild(leafShadow);

    // Also briefly cover the opposite half until midpoint (90deg) so the opposite page updates right as the leaf passes center!
    const staticHalf = document.createElement('div');
    staticHalf.className = 'anim-leaf';
    const oldSnapCopy = oldSnap.cloneNode(true);
    if (turnLeftToRight) {
      staticHalf.style.left = '50%';
      oldSnapCopy.style.width = '200%';
      oldSnapCopy.style.left = '-100%';
    } else {
      staticHalf.style.left = '0';
      oldSnapCopy.style.width = '200%';
      oldSnapCopy.style.left = '0';
    }
    staticHalf.appendChild(oldSnapCopy);

    // Dynamic cast shadow on the receiving page
    const castShadow = document.createElement('div');
    castShadow.style.position = 'absolute';
    castShadow.style.top = '0';
    castShadow.style.bottom = '0';
    castShadow.style.width = '50%';
    castShadow.style.left = turnLeftToRight ? '50%' : '0';
    castShadow.style.pointerEvents = 'none';

    this.overlayEl.appendChild(staticHalf);
    this.overlayEl.appendChild(castShadow);
    this.overlayEl.appendChild(leaf);

    const midAngle = turnLeftToRight ? 'rotateY(92deg)' : 'rotateY(-92deg)';
    const aLeaf = leaf.animate(
      [
        { transform: 'rotateY(0deg)', filter: 'brightness(1)' },
        { transform: midAngle, filter: 'brightness(0.84)' }
      ],
      { duration: duration * 0.68, easing: 'cubic-bezier(0.4, 0.0, 0.7, 0.45)', fill: 'forwards' }
    );

    const aShade = leafShadow.animate(
      [
        { background: 'linear-gradient(to right, rgba(0,0,0,0), rgba(0,0,0,0))' },
        { background: 'linear-gradient(to right, rgba(30,20,10,0.06), rgba(30,20,10,0.28))' }
      ],
      { duration: duration * 0.68, easing: 'ease-in', fill: 'forwards' }
    );

    const aStatic = staticHalf.animate(
      [
        { opacity: 1, offset: 0 },
        { opacity: 1, offset: 0.56 },
        { opacity: 0, offset: 1 }
      ],
      { duration, easing: 'ease-out', fill: 'forwards' }
    );

    const aCast = castShadow.animate(
      [
        { background: 'rgba(20,12,4,0)', offset: 0 },
        { background: 'rgba(20,12,4,0.22)', offset: 0.55 },
        { background: 'rgba(20,12,4,0)', offset: 1 }
      ],
      { duration, easing: 'ease-out', fill: 'forwards' }
    );

    this._track(aLeaf);
    this._track(aShade);
    this._track(aCast);
    this._track(aStatic, () => this.cancel());
  }

  // 2. AlphaBlend (Cross-Fade)
  _playAlphaBlend(oldSnap, duration) {
    this.overlayEl.appendChild(oldSnap);
    const anim = oldSnap.animate(
      [{ opacity: 1 }, { opacity: 0 }],
      { duration, easing: 'ease-out', fill: 'forwards' }
    );
    this._track(anim, () => this.cancel());
  }

  // 3. SlideClear (Directional Slide Out)
  _playSlideClear(oldSnap, duration, turnLeftToRight) {
    this.overlayEl.appendChild(oldSnap);
    const tx = turnLeftToRight ? 'translateX(100%)' : 'translateX(-100%)';
    oldSnap.style.boxShadow = turnLeftToRight
      ? '-12px 0 28px rgba(0,0,0,0.18)'
      : '12px 0 28px rgba(0,0,0,0.18)';
    const anim = oldSnap.animate(
      [
        { transform: 'translateX(0%)', opacity: 1 },
        { transform: tx, opacity: 0.85 }
      ],
      { duration, easing: 'cubic-bezier(0.25, 0.8, 0.25, 1)', fill: 'forwards' }
    );
    this._track(anim, () => this.cancel());
  }

  // 4. BarClear (Venetian Blinds)
  _playBarClear(oldSnap, duration, turnLeftToRight) {
    const count = 10;
    const pct = 100 / count;
    let lastAnim = null;

    for (let i = 0; i < count; i++) {
      const bar = document.createElement('div');
      bar.style.position = 'absolute';
      bar.style.top = '0';
      bar.style.bottom = '0';
      bar.style.left = `${i * pct}%`;
      bar.style.width = `${pct + 0.2}%`;
      bar.style.overflow = 'hidden';

      const inner = oldSnap.cloneNode(true);
      inner.style.width = `${count * 100}%`;
      inner.style.left = `${-i * 100}%`;
      bar.appendChild(inner);
      this.overlayEl.appendChild(bar);

      const order = turnLeftToRight ? i : (count - 1 - i);
      const delay = (order / count) * (duration * 0.35);
      const anim = bar.animate(
        [
          { transform: 'scaleX(1)', opacity: 1 },
          { transform: 'scaleX(0)', opacity: 0.4 }
        ],
        {
          duration: duration * 0.65,
          delay,
          easing: 'ease-in-out',
          fill: 'forwards'
        }
      );
      lastAnim = anim;
      this._track(anim);
    }

    if (lastAnim) {
      lastAnim.onfinish = () => this.cancel();
    }
  }

  // 5. LineClear (Crisp Directional Wipe with Leading Edge)
  _playLineClear(oldSnap, duration, turnLeftToRight) {
    this.overlayEl.appendChild(oldSnap);
    const startClip = 'inset(0 0 0 0)';
    const endClip = turnLeftToRight ? 'inset(0 0 0 100%)' : 'inset(0 100% 0 0)';

    const anim = oldSnap.animate(
      [{ clipPath: startClip }, { clipPath: endClip }],
      { duration, easing: 'cubic-bezier(0.35, 0, 0.25, 1)', fill: 'forwards' }
    );
    this._track(anim, () => this.cancel());
  }

  // 6. StripsClear (Staggered Horizontal Strips Slide)
  _playStripsClear(oldSnap, duration, turnLeftToRight) {
    const count = 8;
    const pct = 100 / count;
    let maxEnd = 0;
    let finalAnim = null;

    for (let i = 0; i < count; i++) {
      const strip = document.createElement('div');
      strip.style.position = 'absolute';
      strip.style.left = '0';
      strip.style.right = '0';
      strip.style.top = `${i * pct}%`;
      strip.style.height = `${pct + 0.3}%`;
      strip.style.overflow = 'hidden';

      const inner = oldSnap.cloneNode(true);
      inner.style.height = `${count * 100}%`;
      inner.style.top = `${-i * 100}%`;
      strip.appendChild(inner);
      this.overlayEl.appendChild(strip);

      const dir = (i % 2 === 0) ? (turnLeftToRight ? 1 : -1) : (turnLeftToRight ? -1 : 1);
      const delay = (i / count) * (duration * 0.3);
      const d = duration * 0.7;
      const anim = strip.animate(
        [
          { transform: 'translateX(0%)', opacity: 1 },
          { transform: `translateX(${dir * 105}%)`, opacity: 0.2 }
        ],
        { duration: d, delay, easing: 'cubic-bezier(0.4, 0, 0.2, 1)', fill: 'forwards' }
      );
      this._track(anim);
      if (delay + d >= maxEnd) {
        maxEnd = delay + d;
        finalAnim = anim;
      }
    }

    if (finalAnim) {
      finalAnim.onfinish = () => this.cancel();
    }
  }
}

window.PageFlipAnimator = PageFlipAnimator;
