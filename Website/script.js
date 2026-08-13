import featuresText from './FeaturesEnglish.txt?raw';

/**
 * Draw2D: A rendering wrapper for the Canvas 2D Context.
 * Simplifies drawing geometries, text, and applying modern glows and effects.
 */
class Draw2D {
    constructor(canvasId) {
        this.canvas = document.getElementById(canvasId);
        this.ctx = this.canvas.getContext('2d');
        this.width = 0;
        this.height = 0;
        this.resize();
    }

    /**
     * Resizes the canvas mapping logical units to CSS pixel space
     * and sets high-DPI scaling configurations.
     */
    resize() {
        const rect = this.canvas.getBoundingClientRect();
        this.width = rect.width;
        this.height = rect.height;
        
        // High DPI setup
        const dpr = window.devicePixelRatio || 1;
        this.canvas.width = rect.width * dpr;
        this.canvas.height = rect.height * dpr;
        this.ctx.resetTransform();
        this.ctx.scale(dpr, dpr);
    }

    /**
     * Clears the background and overlays a technical Grid pattern.
     */
    ClearBG(color) {
        this.ctx.fillStyle = color;
        this.ctx.fillRect(0, 0, this.width, this.height);

        // Tech grid lines
        this.ctx.strokeStyle = 'rgba(255, 255, 255, 0.015)';
        this.ctx.lineWidth = 1;
        const gridSpacing = 20;

        this.ctx.beginPath();
        for (let x = 0; x < this.width; x += gridSpacing) {
            this.ctx.moveTo(x, 0);
            this.ctx.lineTo(x, this.height);
        }
        for (let y = 0; y < this.height; y += gridSpacing) {
            this.ctx.moveTo(0, y);
            this.ctx.lineTo(this.width, y);
        }
        this.ctx.stroke();
    }

    /**
     * Draws a filled and/or stroked rectangle (supports rounded corners).
     */
    rect(x, y, w, h, fillStyle, strokeStyle = null, strokeWidth = 1, radius = 0) {
        this.ctx.save();
        this.ctx.beginPath();
        if (radius > 0) {
            this.ctx.roundRect(x, y, w, h, radius);
        } else {
            this.ctx.rect(x, y, w, h);
        }
        
        if (fillStyle) {
            this.ctx.fillStyle = fillStyle;
            this.ctx.fill();
        }
        if (strokeStyle) {
            this.ctx.strokeStyle = strokeStyle;
            this.ctx.lineWidth = strokeWidth;
            this.ctx.stroke();
        }
        this.ctx.restore();
    }

    /**
     * Draws centered or aligned text onto the Canvas.
     */
    text(str, x, y, font, color, align = 'center', baseline = 'middle') {
        this.ctx.save();
        this.ctx.font = font;
        this.ctx.fillStyle = color;
        this.ctx.textAlign = align;
        this.ctx.textBaseline = baseline;
        this.ctx.fillText(str, x, y);
        this.ctx.restore();
    }

    /**
     * Renders a glowing shadow boundary. Scales the opacity of the fill color smoothly.
     */
    glowRect(x, y, w, h, glowColor, glowRadius = 15, radius = 0, alphaScale = 1.0) {
        this.ctx.save();
        this.ctx.shadowColor = glowColor;
        this.ctx.shadowBlur = glowRadius;
        
        // Parse color values and scale alpha channel smoothly
        const m = glowColor.match(/rgba?\((\d+),\s*(\d+),\s*(\d+)(?:,\s*([\d.]+))?\)/);
        let fill = glowColor;
        if (m) {
            const r = m[1];
            const g = m[2];
            const b = m[3];
            const a = m[4] !== undefined ? parseFloat(m[4]) : 1.0;
            fill = `rgba(${r}, ${g}, ${b}, ${a * alphaScale})`;
        }
        
        this.rect(x, y, w, h, fill, null, 1, radius);
        this.ctx.restore();
    }
}

/**
 * Base Class IControl: Represents any interactive UI element.
 */
class IControl {
    constructor(x, y, width, height) {
        this.x = x;
        this.y = y;
        this.width = width;
        this.height = height;
    }

    /**
     * Boundary detection for mouse coordinates.
     */
    containsPoint(mx, my) {
        return mx >= this.x && mx <= this.x + this.width &&
               my >= this.y && my <= this.y + this.height;
    }

    /**
     * Called every frame to update internal calculations (e.g. cursor states, hover ticks).
     */
    update(mx, my) {
        // Implemented by subclasses
    }

    /**
     * Renders the control onto the screen.
     */
    draw(draw2D) {
        // Implemented by subclasses
    }
}

/**
 * Component Class IButton: Represents a clickable button with dark/light gray gradient.
 */
class IButton extends IControl {
    constructor(x, y, width, height, text, onClick) {
        super(x, y, width, height);
        this.text = text;
        this.onClickCallback = onClick;

        this.isHovered = false;
        this.hoverProgress = 0; // Transition state between 0.0 and 1.0
        this.ripples = [];      // Visual click ripple ripples
    }

    update(mx, my) {
        this.isHovered = this.containsPoint(mx, my);

        // Gradual color interpolation trigger (rate slowed from 0.15 to 0.06)
        const targetHover = this.isHovered ? 1 : 0;
        this.hoverProgress += (targetHover - this.hoverProgress) * 0.06;

        // Process active button ripples
        this.ripples.forEach((ripple, idx) => {
            ripple.radius += ripple.speed;
            ripple.alpha -= 0.05;
            if (ripple.alpha <= 0) {
                this.ripples.splice(idx, 1);
            }
        });
    }

    /**
     * Executes when the manager detects a click inside bounds.
     */
    onClick(mx, my) {
        // Add a visual ripple centered at the click coordinates
        this.ripples.push({
            x: mx,
            y: my,
            radius: 0,
            speed: 3.5,
            alpha: 1.0
        });

        // Trigger callback
        if (this.onClickCallback) {
            this.onClickCallback(mx, my);
        }
    }

    draw(draw2D) {
        const ctx = draw2D.ctx;

        // Interpolate gradient colors based on hoverProgress (dark gray to light gray)
        const startColor = this.interpolate('rgba(45, 45, 52, 0.95)', 'rgba(240, 240, 245, 0.95)', this.hoverProgress);
        const endColor = this.interpolate('rgba(25, 25, 30, 0.95)', 'rgba(215, 215, 220, 0.95)', this.hoverProgress);

        ctx.save();
        const grad = ctx.createLinearGradient(this.x, this.y, this.x, this.y + this.height);
        grad.addColorStop(0, startColor);
        grad.addColorStop(1, endColor);

        // Interpolate borders and text colors (dark text on light background for hover readability)
        const border = this.interpolate('rgba(255, 255, 255, 0.08)', 'rgba(255, 255, 255, 0.45)', this.hoverProgress);
        const textCol = this.interpolate('rgba(220, 220, 225, 0.85)', 'rgba(20, 20, 24, 0.95)', this.hoverProgress);

        // Render hover shadow glow (clean white glow fading in smoothly)
        if (this.hoverProgress > 0.001) {
            draw2D.glowRect(
                this.x + 2, 
                this.y + 2, 
                this.width - 4, 
                this.height - 4, 
                'rgba(255, 255, 255, 0.18)', 
                this.hoverProgress * 15, 
                8,
                this.hoverProgress
            );
        }

        // Draw button shape (stroke width grows smoothly with hover)
        const strokeW = 1.0 + this.hoverProgress * 0.5;
        draw2D.rect(this.x, this.y, this.width, this.height, grad, border, strokeW, 8);
        ctx.restore();

        // Render button click ripples
        if (this.ripples.length > 0) {
            ctx.save();
            ctx.beginPath();
            ctx.roundRect(this.x, this.y, this.width, this.height, 8);
            ctx.clip();

            this.ripples.forEach(ripple => {
                ctx.beginPath();
                ctx.arc(ripple.x, ripple.y, ripple.radius, 0, Math.PI * 2);
                ctx.fillStyle = `rgba(255, 255, 255, ${ripple.alpha * 0.25})`;
                ctx.fill();
            });
            ctx.restore();
        }

        // Draw Text
        const fontSize = 14 + this.hoverProgress * 0.5;
        draw2D.text(
            this.text,
            this.x + this.width / 2,
            this.y + this.height / 2,
            `600 ${fontSize}px var(--font-sans)`,
            textCol
        );

        // Custom detailing outlines (fades in smoothly)
        if (this.hoverProgress > 0.001) {
            ctx.save();
            ctx.strokeStyle = `rgba(255, 255, 255, ${this.hoverProgress * 0.45})`;
            ctx.lineWidth = 1;
            const pad = 2;
            const cLen = 5;

            // Top-left boundary detail
            ctx.beginPath();
            ctx.moveTo(this.x - pad, this.y + cLen);
            ctx.lineTo(this.x - pad, this.y - pad);
            ctx.lineTo(this.x + cLen, this.y - pad);
            ctx.stroke();

            // Bottom-right boundary detail
            ctx.beginPath();
            ctx.moveTo(this.x + this.width + pad, this.y + this.height - cLen);
            ctx.lineTo(this.x + this.width + pad, this.y + this.height + pad);
            ctx.lineTo(this.x + this.width - cLen, this.y + this.height + pad);
            ctx.stroke();
            ctx.restore();
        }
    }

    /**
     * Interpolates between colors (rgba).
     */
    interpolate(color1, color2, t) {
        const parse = (str) => {
            const m = str.match(/rgba?\((\d+),\s*(\d+),\s*(\d+)(?:,\s*([\d.]+))?\)/);
            if (m) {
                return [
                    parseInt(m[1]),
                    parseInt(m[2]),
                    parseInt(m[3]),
                    m[4] !== undefined ? parseFloat(m[4]) : 1.0
                ];
            }
            return [255, 255, 255, 1.0];
        };

        const c1 = parse(color1);
        const c2 = parse(color2);

        const r = Math.round(c1[0] + (c2[0] - c1[0]) * t);
        const g = Math.round(c1[1] + (c2[1] - c1[1]) * t);
        const b = Math.round(c1[2] + (c2[2] - c1[2]) * t);
        const a = c1[3] + (c2[3] - c1[3]) * t;

        return `rgba(${r}, ${g}, ${b}, ${a})`;
    }
}

/**
 * Component Class INavBar: Represents a header navigation list control.
 */
class INavBar extends IControl {
    constructor(x, y, width, height, items, onSelect, isSubNav = false) {
        super(x, y, width, height);
        this.items = items.map(item => ({
            text: item,
            isHovered: false,
            highlightProgress: item === items[0] ? 1 : 0
        }));
        this.activeItemText = items[0];
        this.itemPadding = 12;
        this.onSelectCallback = onSelect;
        this.isSubNav = isSubNav;
    }

    onClick(mx, my) {
        let currentX = this.x + 20;
        const itemGap = 20;

        this.items.forEach(item => {
            const itemW = item.text.length * 7.5 + 24;
            const isInside = mx >= currentX && mx <= currentX + itemW &&
                             my >= this.y && my <= this.y + this.height;

            if (isInside) {
                this.activeItemText = item.text;
                if (this.onSelectCallback) {
                    this.onSelectCallback(item.text);
                }
            }

            currentX += itemW + itemGap;
        });
    }

    update(mx, my) {
        let currentX = this.x + 20;
        const itemGap = 20;

        this.items.forEach(item => {
            const itemW = item.text.length * 7.5 + 24;
            const isInside = mx >= currentX && mx <= currentX + itemW &&
                             my >= this.y && my <= this.y + this.height;

            item.isHovered = isInside;

            // Highlight if hovered OR active page
            const isActive = item.text === this.activeItemText;
            const targetHighlight = (item.isHovered || isActive) ? 1 : 0;
            item.highlightProgress += (targetHighlight - item.highlightProgress) * 0.06;

            currentX += itemW + itemGap;
        });
    }

    draw(draw2D) {
        const ctx = draw2D.ctx;
        const W = draw2D.width;

        ctx.save();
        if (this.isSubNav) {
            // Brighter solid background
            draw2D.rect(this.x, this.y, W - this.x, this.height, 'rgba(248, 248, 252, 0.98)', null, 0, 6);
        } else {
            // Draw light gray linear gradient from left (this.x) to right edge of screen (W)
            const grad = ctx.createLinearGradient(this.x, this.y, W, this.y);
            grad.addColorStop(0, 'rgba(230, 230, 235, 0.92)');
            grad.addColorStop(0.3, 'rgba(230, 230, 235, 0.65)');
            grad.addColorStop(0.8, 'rgba(230, 230, 235, 0.15)');
            grad.addColorStop(1, 'rgba(230, 230, 235, 0.0)');
            // Background gradient rect
            draw2D.rect(this.x, this.y, W - this.x, this.height, grad, null, 0, 6);
        }
        ctx.restore();

        let currentX = this.x + 20;
        const itemGap = 20;

        this.items.forEach(item => {
            const itemW = item.text.length * 7.5 + 24;

            // Render background highlight (smoothly fading white gradient highlight box)
            if (item.highlightProgress > 0.001) {
                ctx.save();
                const startHighlight = this.interpolate('rgba(255, 255, 255, 0.0)', 'rgba(255, 255, 255, 0.55)', item.highlightProgress);
                const endHighlight = this.interpolate('rgba(255, 255, 255, 0.0)', 'rgba(245, 245, 250, 0.55)', item.highlightProgress);
                const itemGrad = ctx.createLinearGradient(currentX, this.y, currentX, this.y + this.height);
                itemGrad.addColorStop(0, startHighlight);
                itemGrad.addColorStop(1, endHighlight);

                const borderCol = this.interpolate('rgba(255, 255, 255, 0.0)', 'rgba(255, 255, 255, 0.8)', item.highlightProgress);
                const strokeW = 1.0 + item.highlightProgress * 0.2;
                
                draw2D.rect(currentX, this.y, itemW, this.height, itemGrad, borderCol, strokeW, 4);
                ctx.restore();
            }

            // If the item is "Virtual3D" and this is the subnav, draw only the icon centered and preserving aspect ratio
            if (this.isSubNav && item.text === 'Virtual3D') {
                if (window.subnavIcon && window.subnavIcon.complete && window.subnavIcon.naturalWidth > 0) {
                    const iconSize = this.height;
                    const iconX = currentX + itemW / 2 - iconSize / 2;
                    const iconY = this.y + this.height / 2 - iconSize / 2;
                    ctx.save();
                    ctx.globalAlpha = 0.6 + item.highlightProgress * 0.4; // Fade in slightly on hover/active
                    ctx.drawImage(window.subnavIcon, iconX, iconY, iconSize, iconSize);
                    ctx.restore();
                }
            } else {
                // Interpolate text color based on hover highlight (dark gray to black for readability on light bg)
                const textCol = this.interpolate(
                    'rgba(26, 26, 32, 0.65)', // Idle dark gray
                    'rgba(10, 10, 12, 1.0)',   // Hover pure black
                    item.highlightProgress
                );

                draw2D.text(
                    item.text,
                    currentX + itemW / 2,
                    this.y + this.height / 2,
                    `500 13px var(--font-sans)`,
                    textCol
                );
            }

            // Active underline indicator
            if (item.text === this.activeItemText) {
                ctx.save();
                draw2D.rect(
                    currentX + 12,
                    this.y + this.height - 3,
                    itemW - 24,
                    2.5,
                    '#4f46e5', // Sleek indigo accent color
                    null,
                    0,
                    1.25
                );
                ctx.restore();
            }

            currentX += itemW + itemGap;
        });
    }

    interpolate(color1, color2, t) {
        const parse = (str) => {
            const m = str.match(/rgba?\((\d+),\s*(\d+),\s*(\d+)(?:,\s*([\d.]+))?\)/);
            if (m) {
                return [
                    parseInt(m[1]),
                    parseInt(m[2]),
                    parseInt(m[3]),
                    m[4] !== undefined ? parseFloat(m[4]) : 1.0
                ];
            }
            return [255, 255, 255, 1.0];
        };

        const c1 = parse(color1);
        const c2 = parse(color2);

        const r = Math.round(c1[0] + (c2[0] - c1[0]) * t);
        const g = Math.round(c1[1] + (c2[1] - c1[1]) * t);
        const b = Math.round(c1[2] + (c2[2] - c1[2]) * t);
        const a = c1[3] + (c2[3] - c1[3]) * t;

        return `rgba(${r}, ${g}, ${b}, ${a})`;
    }
}

/**
 * Component Class IShowcaseView: Manages showcase views (categories, images grid, fullscreen).
 * Dynamically resolves folder structures and image files at build/runtime using Vite glob features.
 */
class IShowcaseView extends IControl {
    constructor(x, y, width, height) {
        super(x, y, width, height);
        this.state = 'categories'; // 'categories', 'images', 'fullscreen'
        this.activeCategory = null;
        this.activeImage = null;
        
        this.loadedImages = new Map();
        
        // Dynamically build showcase structures from data/showcase directory using Vite's glob loader
        this.categories = this.loadDynamicShowcase();
        
        // Initialize hover registers
        this.hoverProgresses = this.categories.map(() => 0);
        this.thumbnailHoverProgresses = {};
        this.backHoverProgress = 0;
    }

    /**
     * Scans and parses the data/showcase filesystem tree dynamically.
     */
    loadDynamicShowcase() {
        try {
            // Eager scan files inside data/showcase matching typical image extensions
            const modules = import.meta.glob('./data/showcase/**/*.{png,jpg,jpeg,webp,gif,PNG,JPG,JPEG}', { eager: true });
            const filePaths = Object.keys(modules);
            const map = new Map();

            filePaths.forEach(path => {
                const parts = path.split('/');
                if (parts.length >= 5) {
                    const categoryName = parts[3]; // Folder name, e.g. "engine"
                    const fileName = parts.slice(4).join('/'); // File name, e.g. "Screenshot..."

                    if (!map.has(categoryName)) {
                        map.set(categoryName, {
                            id: categoryName,
                            name: categoryName, // Named exactly after the folder name
                            path: `data/showcase/${categoryName}/`,
                            images: []
                        });
                    }
                    map.get(categoryName).images.push(fileName);
                }
            });

            return Array.from(map.values());
        } catch (e) {
            console.error("Vite Glob loader scan failed:", e);
            return [];
        }
    }

    getImage(url) {
        if (this.loadedImages.has(url)) {
            return this.loadedImages.get(url);
        }
        const img = new Image();
        img.src = url;
        this.loadedImages.set(url, img);
        return img;
    }

    containsPoint(mx, my) {
        if (!super.containsPoint(mx, my)) return false;

        if (this.state === 'categories') {
            const centerX = this.x + this.width / 2;
            const centerY = this.y + this.height / 2;
            const cardW = 240;
            const cardH = 180;
            const gap = 40;

            const totalW = (cardW * this.categories.length) + (gap * (this.categories.length - 1));
            const startX = centerX - totalW / 2;
            const cardY = centerY - cardH / 2;

            let overCard = false;
            for (let idx = 0; idx < this.categories.length; idx++) {
                const cx = startX + idx * (cardW + gap);
                if (mx >= cx && mx <= cx + cardW && my >= cardY && my <= cardY + cardH) {
                    overCard = true;
                    break;
                }
            }
            return overCard;
        } else if (this.state === 'images') {
            const hBack = mx >= this.x + 20 && mx <= this.x + 100 && my >= this.y + 10 && my <= this.y + 40;
            if (hBack) return true;

            if (this.activeCategory) {
                const cols = Math.floor((this.width - 40) / 160);
                const thumbW = 140;
                const thumbH = 100;
                const gap = 20;

                const startX = this.x + 20;
                const startY = this.y + 60;

                let overThumb = false;
                this.activeCategory.images.forEach((imgName, idx) => {
                    const col = idx % cols;
                    const row = Math.floor(idx / cols);
                    const tx = startX + col * (thumbW + gap);
                    const ty = startY + row * (thumbH + gap);

                    if (mx >= tx && mx <= tx + thumbW && my >= ty && my <= ty + thumbH) {
                        overThumb = true;
                    }
                });
                return overThumb;
            }
        } else if (this.state === 'fullscreen') {
            return true;
        }
        return false;
    }

    update(mx, my) {
        if (this.state === 'categories') {
            const centerX = this.x + this.width / 2;
            const centerY = this.y + this.height / 2;
            const cardW = 240;
            const cardH = 180;
            const gap = 40;

            const totalW = (cardW * this.categories.length) + (gap * (this.categories.length - 1));
            const startX = centerX - totalW / 2;
            const cardY = centerY - cardH / 2;

            this.categories.forEach((cat, idx) => {
                const cx = startX + idx * (cardW + gap);
                const h = mx >= cx && mx <= cx + cardW && my >= cardY && my <= cardY + cardH;
                if (this.hoverProgresses[idx] === undefined) {
                    this.hoverProgresses[idx] = 0;
                }
                // Slowed highlight speed to 0.06
                this.hoverProgresses[idx] += ((h ? 1 : 0) - this.hoverProgresses[idx]) * 0.06;
            });

        } else if (this.state === 'images') {
            const hBack = mx >= this.x + 20 && mx <= this.x + 100 && my >= this.y + 10 && my <= this.y + 40;
            // Slowed highlight speed to 0.06
            this.backHoverProgress += ((hBack ? 1 : 0) - this.backHoverProgress) * 0.06;

            if (this.activeCategory) {
                const cols = Math.floor((this.width - 40) / 160);
                const thumbW = 140;
                const thumbH = 100;
                const gap = 20;
                
                const startX = this.x + 20;
                const startY = this.y + 60;

                this.activeCategory.images.forEach((imgName, idx) => {
                    const col = idx % cols;
                    const row = Math.floor(idx / cols);
                    const tx = startX + col * (thumbW + gap);
                    const ty = startY + row * (thumbH + gap);

                    const hThumb = mx >= tx && mx <= tx + thumbW && my >= ty && my <= ty + thumbH;
                    if (this.thumbnailHoverProgresses[idx] === undefined) {
                        this.thumbnailHoverProgresses[idx] = 0;
                    }
                    // Slowed highlight speed to 0.06
                    this.thumbnailHoverProgresses[idx] += ((hThumb ? 1 : 0) - this.thumbnailHoverProgresses[idx]) * 0.06;
                });
            }
        } else if (this.state === 'fullscreen') {
            const hBack = mx >= this.x + 20 && mx <= this.x + 100 && my >= this.y + 10 && my <= this.y + 40;
            // Slowed highlight speed to 0.06
            this.backHoverProgress += ((hBack ? 1 : 0) - this.backHoverProgress) * 0.06;
        }
    }

    onClick(mx, my) {
        if (this.state === 'categories') {
            const centerX = this.x + this.width / 2;
            const centerY = this.y + this.height / 2;
            const cardW = 240;
            const cardH = 180;
            const gap = 40;

            const totalW = (cardW * this.categories.length) + (gap * (this.categories.length - 1));
            const startX = centerX - totalW / 2;
            const cardY = centerY - cardH / 2;

            for (let idx = 0; idx < this.categories.length; idx++) {
                const cx = startX + idx * (cardW + gap);
                if (mx >= cx && mx <= cx + cardW && my >= cardY && my <= cardY + cardH) {
                    this.activeCategory = this.categories[idx];
                    this.state = 'images';
                    this.thumbnailHoverProgresses = {};
                    this.activeCategory.images.forEach(imgName => this.getImage(this.activeCategory.path + imgName));
                    break;
                }
            }
        } else if (this.state === 'images') {
            const hBack = mx >= this.x + 20 && mx <= this.x + 100 && my >= this.y + 10 && my <= this.y + 40;
            if (hBack) {
                this.state = 'categories';
                this.activeCategory = null;
                return;
            }

            if (this.activeCategory) {
                const cols = Math.floor((this.width - 40) / 160);
                const thumbW = 140;
                const thumbH = 100;
                const gap = 20;

                const startX = this.x + 20;
                const startY = this.y + 60;

                this.activeCategory.images.forEach((imgName, idx) => {
                    const col = idx % cols;
                    const row = Math.floor(idx / cols);
                    const tx = startX + col * (thumbW + gap);
                    const ty = startY + row * (thumbH + gap);

                    if (mx >= tx && mx <= tx + thumbW && my >= ty && my <= ty + thumbH) {
                        this.activeImage = imgName;
                        this.state = 'fullscreen';
                    }
                });
            }
        } else if (this.state === 'fullscreen') {
            this.state = 'images';
            this.activeImage = null;
        }
    }

    draw(draw2D) {
        if (this.state === 'categories') {
            this.drawCategories(draw2D);
        } else if (this.state === 'images') {
            this.drawImages(draw2D);
        } else if (this.state === 'fullscreen') {
            this.drawFullscreen(draw2D);
        }
    }

    drawCategories(draw2D) {
        const ctx = draw2D.ctx;
        const centerX = this.x + this.width / 2;
        const centerY = this.y + this.height / 2;
        const cardW = 240;
        const cardH = 180;
        const gap = 40;

        const totalW = (cardW * this.categories.length) + (gap * (this.categories.length - 1));
        const startX = centerX - totalW / 2;
        const cardY = centerY - cardH / 2;

        this.categories.forEach((cat, idx) => {
            const cx = startX + idx * (cardW + gap);
            const hover = this.hoverProgresses[idx] || 0;
            
            // Draw background glow on hover (fades in smoothly scaling alpha)
            if (hover > 0.001) {
                draw2D.glowRect(
                    cx + 2, 
                    cardY + 2, 
                    cardW - 4, 
                    cardH - 4, 
                    'rgba(255, 255, 255, 0.15)', 
                    hover * 20, 
                    12,
                    hover
                );
            }

            // Draw vertical card gradient (dark gray to light gray)
            const startColor = this.interpolate('rgba(45, 45, 52, 0.45)', 'rgba(240, 240, 245, 0.9)', hover);
            const endColor = this.interpolate('rgba(25, 25, 30, 0.45)', 'rgba(215, 215, 220, 0.9)', hover);
            
            ctx.save();
            const grad = ctx.createLinearGradient(cx, cardY, cx, cardY + cardH);
            grad.addColorStop(0, startColor);
            grad.addColorStop(1, endColor);

            const border = this.interpolate('rgba(255, 255, 255, 0.08)', 'rgba(255, 255, 255, 0.4)', hover);
            const strokeW = 1.0 + hover * 0.5;
            draw2D.rect(cx, cardY, cardW, cardH, grad, border, strokeW, 12);
            ctx.restore();

            // Dynamically load the first image folder preview
            if (cat.images.length > 0) {
                const firstImgUrl = cat.path + cat.images[0];
                const img = this.getImage(firstImgUrl);
                if (img.complete && img.naturalWidth > 0) {
                    ctx.save();
                    ctx.beginPath();
                    ctx.roundRect(cx + 8, cardY + 8, cardW - 16, cardH - 52, 8);
                    ctx.clip();
                    
                    const zoom = 1.0 + hover * 0.06;
                    const iw = cardW - 16;
                    const ih = cardH - 52;
                    ctx.drawImage(
                        img, 
                        cx + 8 - ((iw * zoom - iw) / 2), 
                        cardY + 8 - ((ih * zoom - ih) / 2), 
                        iw * zoom, 
                        ih * zoom
                    );
                    ctx.restore();
                } else {
                    draw2D.rect(cx + 8, cardY + 8, cardW - 16, cardH - 52, 'rgba(255, 255, 255, 0.02)', null, 0, 8);
                }
            } else {
                draw2D.rect(cx + 8, cardY + 8, cardW - 16, cardH - 52, 'rgba(255, 255, 255, 0.02)', null, 0, 8);
            }

            const textCol = this.interpolate('rgba(220, 220, 225, 0.7)', 'rgba(20, 20, 24, 0.95)', hover);
            draw2D.text(
                cat.name, // Displayed exactly after folder name
                cx + cardW / 2,
                cardY + cardH - 26,
                '600 14px var(--font-sans)',
                textCol
            );
        });
    }

    drawImages(draw2D) {
        const ctx = draw2D.ctx;
        if (!this.activeCategory) return;

        this.drawBackButton(draw2D, this.activeCategory.name);

        const cols = Math.floor((this.width - 40) / 160);
        const thumbW = 140;
        const thumbH = 100;
        const gap = 20;

        const startX = this.x + 20;
        const startY = this.y + 60;

        this.activeCategory.images.forEach((imgName, idx) => {
            const col = idx % cols;
            const row = Math.floor(idx / cols);
            const tx = startX + col * (thumbW + gap);
            const ty = startY + row * (thumbH + gap);

            const hover = this.thumbnailHoverProgresses[idx] || 0;

            // Draw hover glow (fades in smoothly scaling alpha)
            if (hover > 0.001) {
                draw2D.glowRect(
                    tx + 2, 
                    ty + 2, 
                    thumbW - 4, 
                    thumbH - 4, 
                    'rgba(255, 255, 255, 0.15)', 
                    hover * 12, 
                    8,
                    hover
                );
            }

            // Draw outer border card vertical gradient (dark gray to light gray)
            const startColor = this.interpolate('rgba(45, 45, 52, 0.35)', 'rgba(240, 240, 245, 0.8)', hover);
            const endColor = this.interpolate('rgba(25, 25, 30, 0.35)', 'rgba(215, 215, 220, 0.8)', hover);

            ctx.save();
            const grad = ctx.createLinearGradient(tx, ty, tx, ty + thumbH);
            grad.addColorStop(0, startColor);
            grad.addColorStop(1, endColor);

            const border = this.interpolate('rgba(255, 255, 255, 0.05)', 'rgba(255, 255, 255, 0.4)', hover);
            const strokeW = 1.0 + hover * 0.5;
            draw2D.rect(tx, ty, thumbW, thumbH, grad, border, strokeW, 8);
            ctx.restore();

            const imgUrl = this.activeCategory.path + imgName;
            const img = this.getImage(imgUrl);
            if (img.complete && img.naturalWidth > 0) {
                ctx.save();
                ctx.beginPath();
                ctx.roundRect(tx + 4, ty + 4, thumbW - 8, thumbH - 8, 6);
                ctx.clip();
                ctx.drawImage(img, tx + 4, ty + 4, thumbW - 8, thumbH - 8);
                ctx.restore();
            } else {
                const pulse = 0.35 + Math.sin(Date.now() * 0.005) * 0.15;
                draw2D.rect(tx + 4, ty + 4, thumbW - 8, thumbH - 8, `rgba(255, 255, 255, ${pulse})`, null, 0, 6);
            }
        });
    }

    drawFullscreen(draw2D) {
        const ctx = draw2D.ctx;
        if (!this.activeCategory || !this.activeImage) return;

        this.drawBackButton(draw2D, 'Back to Gallery');

        const imgUrl = this.activeCategory.path + this.activeImage;
        const img = this.getImage(imgUrl);

        if (img.complete && img.naturalWidth > 0) {
            const availW = this.width - 40;
            const availH = this.height - 80;
            
            const imgRatio = img.naturalWidth / img.naturalHeight;
            const availRatio = availW / availH;

            let drawW, drawH;
            if (imgRatio > availRatio) {
                drawW = availW;
                drawH = availW / imgRatio;
            } else {
                drawH = availH;
                drawW = availH * imgRatio;
            }

            const dx = this.x + 20 + (availW - drawW) / 2;
            const dy = this.y + 60 + (availH - drawH) / 2;

            draw2D.glowRect(dx + 2, dy + 2, drawW - 4, drawH - 4, 'rgba(0,0,0,0.6)', 25, 8);
            
            ctx.save();
            ctx.beginPath();
            ctx.roundRect(dx, dy, drawW, drawH, 8);
            ctx.clip();
            ctx.drawImage(img, dx, dy, drawW, drawH);
            ctx.restore();
            
            draw2D.rect(dx, dy, drawW, drawH, null, 'rgba(255, 255, 255, 0.1)', 1, 8);
        } else {
            const pulse = 0.5 + Math.sin(Date.now() * 0.005) * 0.25;
            draw2D.text(
                'LOADING RESOLUTION...',
                this.x + this.width / 2,
                this.y + this.height / 2,
                'bold 14px var(--font-mono)',
                `rgba(255, 255, 255, ${pulse})`
            );
        }
    }

    drawBackButton(draw2D, titleText) {
        const bx = this.x + 20;
        const by = this.y + 10;
        const bw = 80;
        const bh = 30;

        const hover = this.backHoverProgress;
        const ctx = draw2D.ctx;

        // Draw back button container gradient (dark gray to light gray)
        const startColor = this.interpolate('rgba(45, 45, 52, 0.85)', 'rgba(240, 240, 245, 0.95)', hover);
        const endColor = this.interpolate('rgba(25, 25, 30, 0.85)', 'rgba(215, 215, 220, 0.95)', hover);

        ctx.save();
        const grad = ctx.createLinearGradient(bx, by, bx, by + bh);
        grad.addColorStop(0, startColor);
        grad.addColorStop(1, endColor);

        const border = this.interpolate('rgba(255, 255, 255, 0.12)', 'rgba(255, 255, 255, 0.45)', hover);
        const strokeW = 1.0 + hover * 0.3;
        draw2D.rect(bx, by, bw, bh, grad, border, strokeW, 6);
        ctx.restore();

        const labelCol = this.interpolate('rgba(220, 220, 225, 0.75)', 'rgba(20, 20, 24, 0.95)', hover);
        draw2D.text('< BACK', bx + bw / 2, by + bh / 2, 'bold 11px var(--font-sans)', labelCol);
    }

    interpolate(color1, color2, t) {
        const parse = (str) => {
            const m = str.match(/rgba?\((\d+),\s*(\d+),\s*(\d+)(?:,\s*([\d.]+))?\)/);
            if (m) {
                return [
                    parseInt(m[1]),
                    parseInt(m[2]),
                    parseInt(m[3]),
                    m[4] !== undefined ? parseFloat(m[4]) : 1.0
                ];
            }
            if (str.startsWith('#')) {
                const hex = str.slice(1);
                if (hex.length === 3) {
                    return [
                        parseInt(hex[0] + hex[0], 16),
                        parseInt(hex[1] + hex[1], 16),
                        parseInt(hex[2] + hex[2], 16),
                        1.0
                    ];
                }
                return [
                    parseInt(hex.slice(0, 2), 16),
                    parseInt(hex.slice(2, 4), 16),
                    parseInt(hex.slice(4, 6), 16),
                    1.0
                ];
            }
            return [255, 255, 255, 1.0];
        };

        const c1 = parse(color1);
        const c2 = parse(color2);

        const r = Math.round(c1[0] + (c2[0] - c1[0]) * t);
        const g = Math.round(c1[1] + (c2[1] - c1[1]) * t);
        const b = Math.round(c1[2] + (c2[2] - c1[2]) * t);
        const a = c1[3] + (c2[3] - c1[3]) * t;
        return `rgba(${r}, ${g}, ${b}, ${a})`;
    }
}

/**
 * Component Class ISalesView: Displays the Virtual3D sales pitch.
 */
class ISalesView extends IControl {
    constructor(x, y, width, height) {
        super(x, y, width, height);
        this.contentHeight = 200;
    }

    draw(draw2D) {
        const ctx = draw2D.ctx;
        
        // Draw container panel with dark translucent background
        draw2D.glowRect(this.x, this.y, this.width, this.height, 'rgba(0, 0, 0, 0.25)', 15, 12);
        draw2D.rect(this.x, this.y, this.width, this.height, 'rgba(25, 25, 30, 0.75)', 'rgba(255, 255, 255, 0.08)', 1, 12);
        
        ctx.save();
        const padX = 35;
        const padY = 30;
        
        let currentY = this.y + padY + 10;
        const startX = this.x + padX + 15;
        const maxTextWidth = this.width - padX * 2 - 50;

        // Title (rendered as the V3D icon)
        if (window.subnavIcon && window.subnavIcon.complete && window.subnavIcon.naturalWidth > 0) {
            const iconSize = 84;
            ctx.save();
            ctx.globalAlpha = 0.8;
            ctx.globalCompositeOperation = 'lighter';
            ctx.drawImage(window.subnavIcon, startX, currentY + 5, iconSize, iconSize);
            ctx.restore();
            currentY += iconSize + 16;
        } else {
            draw2D.text("VIRTUAL3D", startX, currentY + 10, '800 24px var(--font-sans)', '#ffffff', 'left', 'top');
            currentY += 36;
        }

        // Subtitle
        draw2D.text("A real-time rendering and simulation workspace.", startX, currentY, '600 13px var(--font-mono)', '#818cf8', 'left', 'top');
        currentY += 28;

        // Divider
        ctx.beginPath();
        ctx.moveTo(startX, currentY);
        ctx.lineTo(startX + maxTextWidth, currentY);
        ctx.strokeStyle = 'rgba(255, 255, 255, 0.08)';
        ctx.lineWidth = 1;
        ctx.stroke();
        currentY += 20;

        // Pitch Text
        const pitchText = "Virtual3D is an integrated, high-performance simulation platform and game engine designed to build interactive 3D applications. It combines a state-of-the-art Vulkan rendering backend with a powerful C# scripting framework. Our core intent is to give developers absolute creative freedom by allowing them to compile and execute C# scripts on the fly. Whether writing entity behavior scripts, custom scene components, global game managers, or bespoke editor tools, Virtual3D provides a unified sandbox where your code immediately shapes the environment. To streamline this workflow, the platform ships with an extensive set of editors—including material editors (for both rasterizer and raytraced materials), particle editors, a full GUI designer, a post-process designer editor, and a full visual logic system for making games without touching a line of code. [Power at your fingertips]";
        
        ctx.font = '400 13px var(--font-sans)';
        const words = pitchText.split(' ');
        let lineStr = '';
        for (let i = 0; i < words.length; i++) {
            const testLine = lineStr + words[i] + ' ';
            const testWidth = ctx.measureText(testLine).width;
            if (testWidth > maxTextWidth && i > 0) {
                draw2D.text(lineStr, startX, currentY, '400 13px var(--font-sans)', 'rgba(220, 220, 225, 0.8)', 'left', 'top');
                currentY += 22;
                lineStr = words[i] + ' ';
            } else {
                lineStr = testLine;
            }
        }
        if (lineStr) {
            draw2D.text(lineStr, startX, currentY, '400 13px var(--font-sans)', 'rgba(220, 220, 225, 0.8)', 'left', 'top');
            currentY += 22;
        }
        currentY += 25;

        // Key Value Propositions
        draw2D.text("WHAT IS IT FOR?", startX, currentY, '700 13px var(--font-mono)', '#a855f7', 'left', 'top');
        currentY += 20;

        const pillars = [
            {
                title: "Real-Time Graphics Pipeline",
                desc: "Test rasterized and ray-traced rendering passes, custom GLSL shader swapping, and post-process chains dynamically."
            },
            {
                title: "Extensive Editor Toolset",
                desc: "Accelerate creation using material editors (for both rasterizer and raytraced materials), particle editors, a full GUI designer, and a post-process designer editor. [Power at your fingertips]"
            },
            {
                title: "Modular Scene Structure",
                desc: "Organize world components using a lightweight entity-component layout designed for predictable cache performance."
            },
            {
                title: "Programmable C# Scripting",
                desc: "Power your games with C# scripts compiled via Roslyn: Entity Behaviors (for update loops & triggers), Custom Components (serialized inspector parameters), and Editor Extensions (custom UI widgets & workflows)."
            },
            {
                title: "GPU-Backed Lightmaps",
                desc: "Compute direct shadows and multi-bounce global illumination with OpenCL raycasting and automatic UV unwrapping."
            },
            {
                title: "Visual Material Compiler",
                desc: "Wire up textures and math nodes in a visual grid to compile custom PBR materials. The same material can be used for both rasterizer and fully GPU-accelerated raytraced pipelines, allowing projects to mix both rendering styles seamlessly in the same scene."
            },
            {
                title: "Visual Logic System",
                desc: "Create gameplay, interactive events, triggers, and narrative flows using visual node graphs without writing a single line of code."
            }
        ];

        pillars.forEach(p => {
            draw2D.text(`■  ${p.title}`, startX, currentY, '600 13px var(--font-sans)', '#ffffff', 'left', 'top');
            currentY += 18;

            ctx.font = '400 13px var(--font-sans)';
            const pWords = p.desc.split(' ');
            let pLine = '';
            for (let i = 0; i < pWords.length; i++) {
                const testLine = pLine + pWords[i] + ' ';
                const testWidth = ctx.measureText(testLine).width;
                if (testWidth > maxTextWidth - 20 && i > 0) {
                    draw2D.text(pLine, startX + 16, currentY, '400 13px var(--font-sans)', 'rgba(220, 220, 225, 0.65)', 'left', 'top');
                    currentY += 18;
                    pLine = pWords[i] + ' ';
                } else {
                    pLine = testLine;
                }
            }
            if (pLine) {
                draw2D.text(pLine, startX + 16, currentY, '400 13px var(--font-sans)', 'rgba(220, 220, 225, 0.65)', 'left', 'top');
                currentY += 18;
            }
            currentY += 12;
        });

        this.contentHeight = currentY + padY + 30 - this.y;
        ctx.restore();
    }
}

/**
 * Component Class IDownloadsView: Displays list of files from downloads.json.
 */
class IDownloadsView extends IControl {
    constructor(x, y, width, height) {
        super(x, y, width, height);
        this.contentHeight = 200;
        this.downloads = [];
        this.loading = true;
        this.error = null;
        this.buttonRects = [];
        this.lastMx = 0;
        this.lastMy = 0;
        this.fetchDownloads();
    }

    async fetchDownloads() {
        try {
            const res = await fetch('/downloads.json');
            if (!res.ok) throw new Error('Failed to load downloads list.');
            this.downloads = await res.json();
            this.loading = false;
        } catch (e) {
            this.error = e.message;
            this.loading = false;
        }
    }

    update(mx, my) {
        this.lastMx = mx;
        this.lastMy = my;
    }

    onClick(mx, my) {
        if (this.buttonRects) {
            for (const btn of this.buttonRects) {
                if (mx >= btn.x && mx <= btn.x + btn.w && my >= btn.y && my <= btn.y + btn.h) {
                    window.open(btn.url, '_blank');
                    break;
                }
            }
        }
    }

    draw(draw2D) {
        const ctx = draw2D.ctx;
        
        // Draw container panel with dark translucent background
        draw2D.glowRect(this.x, this.y, this.width, this.height, 'rgba(0, 0, 0, 0.25)', 15, 12);
        draw2D.rect(this.x, this.y, this.width, this.height, 'rgba(25, 25, 30, 0.75)', 'rgba(255, 255, 255, 0.08)', 1, 12);
        
        ctx.save();
        const padX = 35;
        const padY = 30;
        
        let currentY = this.y + padY + 10;
        const startX = this.x + padX + 15;
        const maxTextWidth = this.width - padX * 2 - 50;

        // Title
        draw2D.text("DOWNLOAD CENTER", startX, currentY, '800 22px var(--font-sans)', '#ffffff', 'left', 'top');
        currentY += 32;

        // Subtitle
        draw2D.text("Get the latest builds, tools, and assets for Virtual3D.", startX, currentY, '600 13px var(--font-mono)', '#818cf8', 'left', 'top');
        currentY += 28;

        // Divider
        ctx.beginPath();
        ctx.moveTo(startX, currentY);
        ctx.lineTo(startX + maxTextWidth, currentY);
        ctx.strokeStyle = 'rgba(255, 255, 255, 0.08)';
        ctx.lineWidth = 1;
        ctx.stroke();
        currentY += 25;

        // Render state (loading/error/downloads list)
        if (this.loading) {
            draw2D.text("Scanning downloads folder...", startX, currentY, '400 13px var(--font-sans)', 'rgba(220, 220, 225, 0.65)', 'left', 'top');
            currentY += 25;
        } else if (this.error) {
            draw2D.text(`Error: ${this.error}`, startX, currentY, '600 13px var(--font-sans)', '#f87171', 'left', 'top');
            currentY += 25;
        } else if (this.downloads.length === 0) {
            draw2D.text("No downloads available currently.", startX, currentY, '400 13px var(--font-sans)', 'rgba(220, 220, 225, 0.65)', 'left', 'top');
            currentY += 25;
        } else {
            this.buttonRects = [];
            
            this.downloads.forEach(dl => {
                const cardH = 90;
                // Draw card background
                draw2D.rect(startX, currentY, maxTextWidth, cardH, 'rgba(30, 30, 35, 0.4)', 'rgba(255, 255, 255, 0.05)', 1, 8);
                
                // File Name
                draw2D.text(dl.name, startX + 15, currentY + 12, '700 14px var(--font-sans)', '#ffffff', 'left', 'top');
                
                // File Size (MB)
                const sizeMB = (dl.size / (1024 * 1024)).toFixed(2);
                draw2D.text(`${sizeMB} MB`, startX + 15, currentY + 30, '600 11px var(--font-mono)', '#a855f7', 'left', 'top');
                
                // Description (wrap text)
                ctx.font = '400 12px var(--font-sans)';
                const descColor = 'rgba(220, 220, 225, 0.7)';
                const descWidth = maxTextWidth - 160;
                
                const descText = dl.description || "No description available.";
                const words = descText.split(' ');
                let lineStr = '';
                let descY = currentY + 46;
                for (let i = 0; i < words.length; i++) {
                    const testLine = lineStr + words[i] + ' ';
                    const testWidth = ctx.measureText(testLine).width;
                    if (testWidth > descWidth && i > 0) {
                        draw2D.text(lineStr, startX + 15, descY, '400 12px var(--font-sans)', descColor, 'left', 'top');
                        descY += 16;
                        lineStr = words[i] + ' ';
                    } else {
                        lineStr = testLine;
                    }
                }
                if (lineStr) {
                    draw2D.text(lineStr, startX + 15, descY, '400 12px var(--font-sans)', descColor, 'left', 'top');
                }

                // Draw Download Button
                const btnW = 100;
                const btnH = 32;
                const btnX = startX + maxTextWidth - btnW - 15;
                const btnY = currentY + (cardH - btnH) / 2;
                
                const isHovered = this.lastMx >= btnX && this.lastMx <= btnX + btnW && this.lastMy >= btnY && this.lastMy <= btnY + btnH;
                
                const btnBg = isHovered ? 'rgba(99, 102, 241, 0.9)' : 'rgba(99, 102, 241, 0.7)';
                draw2D.rect(btnX, btnY, btnW, btnH, btnBg, 'rgba(255, 255, 255, 0.1)', 1, 6);
                draw2D.text("DOWNLOAD", btnX + btnW / 2, btnY + btnH / 2, '700 11px var(--font-sans)', '#ffffff', 'center', 'middle');
                
                this.buttonRects.push({
                    x: btnX,
                    y: btnY,
                    w: btnW,
                    h: btnH,
                    url: dl.url
                });

                currentY += cardH + 15;
            });
        }

        this.contentHeight = currentY + padY + 30 - this.y;
        ctx.restore();
    }
}
/**
 * Component Class IVideosView: Displays list of video files from videos.json and renders video frames inside Canvas in real-time.
 */
class IVideosView extends IControl {
    constructor(x, y, width, height) {
        super(x, y, width, height);
        this.contentHeight = 200;
        this.videos = [];
        this.loading = true;
        this.error = null;
        this.buttonRects = [];
        this.lastMx = 0;
        this.lastMy = 0;
        this.playingVideo = null;
        
        // Setup HTML5 video element programmatically
        this.videoElement = document.createElement('video');
        this.videoElement.crossOrigin = 'anonymous';
        this.videoElement.autoplay = false;
        this.videoElement.playsInline = true;
        this.videoElement.style.display = 'none';
        document.body.appendChild(this.videoElement);
        
        this.fetchVideos();
    }

    async fetchVideos() {
        try {
            const res = await fetch('/videos.json');
            if (!res.ok) throw new Error('Failed to load videos list.');
            this.videos = await res.json();
            this.loading = false;
        } catch (e) {
            this.error = e.message;
            this.loading = false;
        }
    }

    cleanup() {
        if (this.videoElement) {
            this.videoElement.pause();
            this.videoElement.src = "";
            this.playingVideo = null;
        }
    }

    update(mx, my) {
        this.lastMx = mx;
        this.lastMy = my;
    }

    containsPoint(mx, my) {
        if (this.playingVideo) {
            return true; // Capture all screen clicks when modal is open
        }
        return super.containsPoint(mx, my);
    }

    onClick(mx, my) {
        if (this.playingVideo) {
            const screenW = this.canvasW || this.width;
            const screenH = this.canvasH || this.height;
            const screenX = this.canvasW ? 0 : this.x;
            const screenY = this.canvasH ? 0 : this.y;

            const modalW = Math.min(800, screenW * 0.9);
            const modalH = Math.min(600, screenH * 0.85);
            const modalX = screenX + (screenW - modalW) / 2;
            const modalY = screenY + (screenH - modalH) / 2;

            // 1. Close Button click
            if (this.closeBtnRect && mx >= this.closeBtnRect.x && mx <= this.closeBtnRect.x + this.closeBtnRect.w && my >= this.closeBtnRect.y && my <= this.closeBtnRect.y + this.closeBtnRect.h) {
                this.cleanup();
                return;
            }
            
            // 2. Play/Pause button click
            if (this.playBtnRect && mx >= this.playBtnRect.x && mx <= this.playBtnRect.x + this.playBtnRect.w && my >= this.playBtnRect.y && my <= this.playBtnRect.y + this.playBtnRect.h) {
                if (this.videoElement.paused) {
                    this.videoElement.play();
                } else {
                    this.videoElement.pause();
                }
                return;
            }

            // 3. Timeline Scrubber seeking click
            if (this.timelineRect && mx >= this.timelineRect.x && mx <= this.timelineRect.x + this.timelineRect.w && my >= this.timelineRect.y && my <= this.timelineRect.y + this.timelineRect.h) {
                const clickProgress = (mx - this.timelineRect.x) / this.timelineRect.w;
                const duration = this.videoElement.duration || 0;
                this.videoElement.currentTime = clickProgress * duration;
                return;
            }
            
            // 4. Click screen area play/pause toggle
            const videoAreaY = modalY + 60;
            const videoAreaH = modalH - 220;
            const videoAreaW = modalW - 50;
            const videoAreaX = modalX + 25;
            if (mx >= videoAreaX && mx <= videoAreaX + videoAreaW && my >= videoAreaY && my <= videoAreaY + videoAreaH) {
                if (this.videoElement.paused) {
                    this.videoElement.play();
                } else {
                    this.videoElement.pause();
                }
            }
            return;
        }

        if (this.buttonRects) {
            for (const btn of this.buttonRects) {
                if (mx >= btn.x && mx <= btn.x + btn.w && my >= btn.y && my <= btn.y + btn.h) {
                    this.playingVideo = btn.video;
                    this.videoElement.src = btn.url;
                    this.videoElement.load();
                    this.videoElement.play().catch(err => {
                        console.error("Video play failed:", err);
                    });
                    break;
                }
            }
        }
    }

    draw(draw2D) {
        this.canvasW = draw2D.width;
        this.canvasH = draw2D.height;
        const ctx = draw2D.ctx;

        if (this.playingVideo) {
            // Draw background dimming overlay on entire canvas
            draw2D.rect(0, 0, draw2D.width, draw2D.height, 'rgba(10, 10, 15, 0.65)');

            // Centered Modal dimensions relative to canvas
            const modalW = Math.min(800, draw2D.width * 0.9);
            const modalH = Math.min(600, draw2D.height * 0.85);
            const modalX = (draw2D.width - modalW) / 2;
            const modalY = (draw2D.height - modalH) / 2;

            // Draw Modal Background
            draw2D.glowRect(modalX, modalY, modalW, modalH, 'rgba(0, 0, 0, 0.45)', 20, 12);
            draw2D.rect(modalX, modalY, modalW, modalH, 'rgba(20, 20, 25, 0.96)', 'rgba(255, 255, 255, 0.1)', 1, 12);

            // Modal Title
            draw2D.text(this.playingVideo.name, modalX + 25, modalY + 20, '700 16px var(--font-sans)', '#ffffff', 'left', 'top');

            // Close Button
            const closeW = 28;
            const closeH = 28;
            const closeX = modalX + modalW - closeW - 20;
            const closeY = modalY + 16;
            const isCloseHovered = this.lastMx >= closeX && this.lastMx <= closeX + closeW && this.lastMy >= closeY && this.lastMy <= closeY + closeH;
            const closeBg = isCloseHovered ? 'rgba(239, 68, 68, 0.9)' : 'rgba(255, 255, 255, 0.05)';
            draw2D.rect(closeX, closeY, closeW, closeH, closeBg, 'rgba(255, 255, 255, 0.1)', 1, 14);
            draw2D.text("✕", closeX + closeW / 2, closeY + closeH / 2, '700 11px var(--font-sans)', '#ffffff', 'center', 'middle');

            // Video Player area inside the modal
            const videoAreaY = modalY + 60;
            const videoAreaH = modalH - 220;
            const videoAreaW = modalW - 50;
            const videoAreaX = modalX + 25;

            // Draw video player screen container
            draw2D.rect(videoAreaX, videoAreaY, videoAreaW, videoAreaH, '#000000', 'rgba(255, 255, 255, 0.05)', 1, 6);

            let drawW = videoAreaW;
            let drawH = videoAreaH;
            let drawX = videoAreaX;
            let drawY = videoAreaY;

            if (this.videoElement.videoWidth > 0 && this.videoElement.videoHeight > 0) {
                const videoRatio = this.videoElement.videoWidth / this.videoElement.videoHeight;
                const areaRatio = videoAreaW / videoAreaH;
                if (videoRatio > areaRatio) {
                    drawW = videoAreaW;
                    drawH = videoAreaW / videoRatio;
                } else {
                    drawH = videoAreaH;
                    drawW = videoAreaH * videoRatio;
                }
                drawX = videoAreaX + (videoAreaW - drawW) / 2;
                drawY = videoAreaY + (videoAreaH - drawH) / 2;
            }

            if (this.videoElement.readyState >= 2) {
                ctx.drawImage(this.videoElement, drawX, drawY, drawW, drawH);
                
                // Tech CRT Scanlines
                ctx.strokeStyle = 'rgba(255, 255, 255, 0.03)';
                ctx.lineWidth = 1;
                for (let sy = drawY + 4; sy < drawY + drawH; sy += 4) {
                    ctx.beginPath();
                    ctx.moveTo(drawX, sy);
                    ctx.lineTo(drawX + drawW, sy);
                    ctx.stroke();
                }
            } else {
                draw2D.text("Loading stream...", videoAreaX + videoAreaW / 2, videoAreaY + videoAreaH / 2, '600 13px var(--font-mono)', '#a855f7', 'center', 'middle');
            }

            // Interactive Controls area
            const controlsY = videoAreaY + videoAreaH + 12;
            const controlsW = videoAreaW;
            const controlsX = videoAreaX;

            // Scrubber Timeline Progress Bar
            const barY = controlsY;
            const barH = 5;
            const barW = controlsW;
            const barX = controlsX;
            
            const duration = this.videoElement.duration || 1;
            const currentTime = this.videoElement.currentTime || 0;
            const progress = currentTime / duration;
            
            // Draw track background and filled timeline
            draw2D.rect(barX, barY, barW, barH, 'rgba(255, 255, 255, 0.1)', null, 0, 2);
            draw2D.rect(barX, barY, barW * progress, barH, '#6366f1', null, 0, 2);
            
            const handleX = barX + barW * progress;
            ctx.beginPath();
            ctx.arc(handleX, barY + barH / 2, 6, 0, Math.PI * 2);
            ctx.fillStyle = '#ffffff';
            ctx.shadowColor = '#6366f1';
            ctx.shadowBlur = 6;
            ctx.fill();
            ctx.shadowBlur = 0;

            this.timelineRect = { x: barX, y: barY - 5, w: barW, h: barH + 10 };

            // Control Buttons
            const buttonsY = controlsY + 15;
            const playBtnW = 60;
            const playBtnH = 24;
            const playBtnX = controlsX;
            const isPlayHovered = this.lastMx >= playBtnX && this.lastMx <= playBtnX + playBtnW && this.lastMy >= buttonsY && this.lastMy <= buttonsY + playBtnH;
            const playBtnBg = isPlayHovered ? 'rgba(99, 102, 241, 0.2)' : 'rgba(255, 255, 255, 0.05)';
            draw2D.rect(playBtnX, buttonsY, playBtnW, playBtnH, playBtnBg, 'rgba(255, 255, 255, 0.1)', 1, 4);
            
            const isPaused = this.videoElement.paused;
            const playLabel = isPaused ? "PLAY" : "PAUSE";
            draw2D.text(playLabel, playBtnX + playBtnW / 2, buttonsY + playBtnH / 2, '700 9px var(--font-sans)', '#ffffff', 'center', 'middle');
            
            this.playBtnRect = { x: playBtnX, y: buttonsY, w: playBtnW, h: playBtnH };

            // Render Duration elapsed timestamp text
            const formatTime = (secs) => {
                const m = Math.floor(secs / 60);
                const s = Math.floor(secs % 60).toString().padStart(2, '0');
                return `${m}:${s}`;
            };
            const timeStr = `${formatTime(currentTime)} / ${formatTime(duration)}`;
            draw2D.text(timeStr, playBtnX + playBtnW + 15, buttonsY + playBtnH / 2, '600 12px var(--font-mono)', 'rgba(220, 220, 225, 0.6)', 'left', 'middle');

            // Video Description
            const descY = buttonsY + playBtnH + 20;
            draw2D.text("DESCRIPTION", controlsX, descY, '700 11px var(--font-mono)', '#a855f7', 'left', 'top');

            ctx.font = '400 12px var(--font-sans)';
            const descColor = 'rgba(220, 220, 225, 0.85)';
            const descText = this.playingVideo.description || "No description available.";
            const words = descText.split(' ');
            let lineStr = '';
            let currentDescY = descY + 16;
            for (let i = 0; i < words.length; i++) {
                const testLine = lineStr + words[i] + ' ';
                const testWidth = ctx.measureText(testLine).width;
                if (testWidth > controlsW && i > 0) {
                    draw2D.text(lineStr, controlsX, currentDescY, '400 12px var(--font-sans)', descColor, 'left', 'top');
                    currentDescY += 18;
                    lineStr = words[i] + ' ';
                } else {
                    lineStr = testLine;
                }
            }
            if (lineStr) {
                draw2D.text(lineStr, controlsX, currentDescY, '400 12px var(--font-sans)', descColor, 'left', 'top');
            }

            this.closeBtnRect = { x: closeX, y: closeY, w: closeW, h: closeH };

            this.contentHeight = modalH + 100;
            ctx.restore();
            return;
        }
        
        draw2D.glowRect(this.x, this.y, this.width, this.height, 'rgba(0, 0, 0, 0.25)', 15, 12);
        draw2D.rect(this.x, this.y, this.width, this.height, 'rgba(25, 25, 30, 0.75)', 'rgba(255, 255, 255, 0.08)', 1, 12);
        
        ctx.save();
        const padX = 35;
        const padY = 30;
        
        let currentY = this.y + padY + 10;
        const startX = this.x + padX + 15;
        const maxTextWidth = this.width - padX * 2 - 50;

        draw2D.text("VIDEO GALLERY", startX, currentY, '800 22px var(--font-sans)', '#ffffff', 'left', 'top');
        currentY += 32;

        draw2D.text("Watch Virtual3D engine features and editor gameplay recordings directly inside the Canvas.", startX, currentY, '600 13px var(--font-mono)', '#818cf8', 'left', 'top');
        currentY += 28;

        ctx.beginPath();
        ctx.moveTo(startX, currentY);
        ctx.lineTo(startX + maxTextWidth, currentY);
        ctx.strokeStyle = 'rgba(255, 255, 255, 0.08)';
        ctx.lineWidth = 1;
        ctx.stroke();
        currentY += 25;

        if (this.loading) {
            draw2D.text("Scanning videos folder...", startX, currentY, '400 13px var(--font-sans)', 'rgba(220, 220, 225, 0.65)', 'left', 'top');
            currentY += 25;
        } else if (this.error) {
            draw2D.text(`Error: ${this.error}`, startX, currentY, '600 13px var(--font-sans)', '#f87171', 'left', 'top');
            currentY += 25;
        } else if (this.videos.length === 0) {
            draw2D.text("No videos available currently.", startX, currentY, '400 13px var(--font-sans)', 'rgba(220, 220, 225, 0.65)', 'left', 'top');
            currentY += 25;
        } else {
            this.buttonRects = [];
            
            this.videos.forEach(v => {
                const cardH = 90;
                draw2D.rect(startX, currentY, maxTextWidth, cardH, 'rgba(30, 30, 35, 0.4)', 'rgba(255, 255, 255, 0.05)', 1, 8);
                
                draw2D.text(v.name, startX + 15, currentY + 12, '700 14px var(--font-sans)', '#ffffff', 'left', 'top');
                
                const sizeMB = (v.size / (1024 * 1024)).toFixed(2);
                draw2D.text(`${sizeMB} MB`, startX + 15, currentY + 30, '600 11px var(--font-mono)', '#a855f7', 'left', 'top');
                
                ctx.font = '400 12px var(--font-sans)';
                const descColor = 'rgba(220, 220, 225, 0.7)';
                const descWidth = maxTextWidth - 160;
                
                const descText = v.description || "No description available.";
                const words = descText.split(' ');
                let lineStr = '';
                let descY = currentY + 46;
                for (let i = 0; i < words.length; i++) {
                    const testLine = lineStr + words[i] + ' ';
                    const testWidth = ctx.measureText(testLine).width;
                    if (testWidth > descWidth && i > 0) {
                        draw2D.text(lineStr, startX + 15, descY, '400 12px var(--font-sans)', descColor, 'left', 'top');
                        descY += 16;
                        lineStr = words[i] + ' ';
                    } else {
                        lineStr = testLine;
                    }
                }
                if (lineStr) {
                    draw2D.text(lineStr, startX + 15, descY, '400 12px var(--font-sans)', descColor, 'left', 'top');
                }

                const btnW = 100;
                const btnH = 32;
                const btnX = startX + maxTextWidth - btnW - 15;
                const btnY = currentY + (cardH - btnH) / 2;
                
                const isHovered = this.lastMx >= btnX && this.lastMx <= btnX + btnW && this.lastMy >= btnY && this.lastMy <= btnY + btnH;
                
                const btnBg = isHovered ? 'rgba(129, 140, 248, 0.9)' : 'rgba(129, 140, 248, 0.7)';
                draw2D.rect(btnX, btnY, btnW, btnH, btnBg, 'rgba(255, 255, 255, 0.1)', 1, 6);
                draw2D.text("PLAY VIDEO", btnX + btnW / 2, btnY + btnH / 2, '700 11px var(--font-sans)', '#ffffff', 'center', 'middle');
                
                this.buttonRects.push({
                    x: btnX,
                    y: btnY,
                    w: btnW,
                    h: btnH,
                    url: v.url,
                    video: v
                });

                currentY += cardH + 15;
            });
        }

        this.contentHeight = currentY + padY + 30 - this.y;
        ctx.restore();
    }
}

class IFeaturesView extends IControl {
    constructor(x, y, width, height, textContent) {
        super(x, y, width, height);
        this.contentHeight = 200;
        this.rawText = textContent;
        this.parsedLines = [];
        this.parseText();
    }

    parseText() {
        const lines = this.rawText.split('\n');
        
        lines.forEach(line => {
            const trimmed = line.trim();
            if (!trimmed) {
                this.parsedLines.push({ type: 'empty' });
                return;
            }
            
            // Dividers
            if (trimmed.startsWith('===') || trimmed.startsWith('---')) {
                this.parsedLines.push({ type: 'divider', content: trimmed });
                return;
            }
            
            // Category headers like [ Vulkan Graphics & Hardware Ray Tracing ]
            const categoryMatch = trimmed.match(/^\[\s*(.*?)\s*\]$/);
            if (categoryMatch) {
                this.parsedLines.push({ type: 'category', content: categoryMatch[1] });
                return;
            }
            
            // Section headers
            if (trimmed === 'GAME ENGINE CORE' || trimmed === 'GAME EDITOR TOOLSET' || trimmed === 'VIRTUAL3D ENGINE & EDITOR FEATURE LIST') {
                this.parsedLines.push({ type: 'header', content: trimmed });
                return;
            }
            
            // Feature bullets
            if (trimmed.startsWith('•')) {
                const content = trimmed.substring(1).trim();
                const colonIndex = content.indexOf(':');
                if (colonIndex !== -1) {
                    const featureTitle = content.substring(0, colonIndex).trim();
                    const featureDesc = content.substring(colonIndex + 1).trim();
                    this.parsedLines.push({ type: 'feature', title: featureTitle, desc: featureDesc });
                } else {
                    this.parsedLines.push({ type: 'bullet', content: content });
                }
                return;
            }
            
            // Fallback plain text
            this.parsedLines.push({ type: 'text', content: trimmed });
        });
    }

    draw(draw2D) {
        const ctx = draw2D.ctx;
        
        // Draw container panel with dark translucent background
        draw2D.glowRect(this.x, this.y, this.width, this.height, 'rgba(0, 0, 0, 0.25)', 15, 12);
        draw2D.rect(this.x, this.y, this.width, this.height, 'rgba(25, 25, 30, 0.75)', 'rgba(255, 255, 255, 0.08)', 1, 12);
        
        ctx.save();
        const padX = 25;
        const padY = 20;
        
        let currentY = this.y + padY + 10;
        const startX = this.x + padX + 10;
        const maxTextWidth = this.width - padX * 2 - 40;
        
        this.parsedLines.forEach(line => {
            if (line.type === 'empty') {
                currentY += 15;
            } else if (line.type === 'divider') {
                ctx.beginPath();
                ctx.moveTo(startX, currentY + 5);
                ctx.lineTo(startX + maxTextWidth, currentY + 5);
                ctx.strokeStyle = 'rgba(255, 255, 255, 0.08)';
                ctx.lineWidth = 1;
                ctx.stroke();
                currentY += 15;
            } else if (line.type === 'header') {
                const isMainTitle = line.content.includes('FEATURE LIST');
                const font = isMainTitle ? '800 22px var(--font-sans)' : '700 18px var(--font-sans)';
                const color = isMainTitle ? '#ffffff' : '#818cf8';
                draw2D.text(line.content, startX, currentY + 10, font, color, 'left', 'top');
                currentY += isMainTitle ? 40 : 35;
            } else if (line.type === 'category') {
                draw2D.text(line.content.toUpperCase(), startX, currentY + 8, '700 13px var(--font-mono)', '#a855f7', 'left', 'top');
                currentY += 28;
            } else if (line.type === 'feature') {
                ctx.font = '600 13px var(--font-sans)';
                const titleWidth = ctx.measureText(`• ${line.title}: `).width;
                
                // Draw title
                draw2D.text(`• ${line.title}:`, startX, currentY, '600 13px var(--font-sans)', '#ffffff', 'left', 'top');
                
                // Wrap and draw description
                const descFont = '400 13px var(--font-sans)';
                const descColor = 'rgba(220, 220, 225, 0.75)';
                const words = line.desc.split(' ');
                let lineStr = '';
                let isFirstLine = true;
                
                ctx.font = descFont;
                
                for (let i = 0; i < words.length; i++) {
                    const testLine = lineStr + words[i] + ' ';
                    const testWidth = ctx.measureText(testLine).width;
                    const limit = maxTextWidth - (isFirstLine ? titleWidth : 20);
                    
                    if (testWidth > limit && i > 0) {
                        const drawX = isFirstLine ? startX + titleWidth : startX + 20;
                        draw2D.text(lineStr, drawX, currentY, descFont, descColor, 'left', 'top');
                        currentY += 20;
                        lineStr = words[i] + ' ';
                        isFirstLine = false;
                    } else {
                        lineStr = testLine;
                    }
                }
                
                if (lineStr) {
                    const drawX = isFirstLine ? startX + titleWidth : startX + 20;
                    draw2D.text(lineStr, drawX, currentY, descFont, descColor, 'left', 'top');
                    currentY += 20;
                }
                currentY += 8;
            } else if (line.type === 'bullet') {
                draw2D.text(`• ${line.content}`, startX + 10, currentY, '400 13px var(--font-sans)', 'rgba(220, 220, 225, 0.75)', 'left', 'top');
                currentY += 22;
            } else if (line.type === 'text') {
                draw2D.text(line.content, startX, currentY, '400 13px var(--font-sans)', 'rgba(220, 220, 225, 0.8)', 'left', 'top');
                currentY += 22;
            }
        });
        
        this.contentHeight = currentY + padY + 30 - this.y;
        ctx.restore();
    }
}

/**
 * Manager Class WebUI: Manages control registration, runs requestAnimationFrame,
 * handles pointer intersections, and generates temporary spark / text animations.
 */
class WebUI {
    constructor(canvasId, draw2D) {
        this.draw2D = draw2D;
        this.canvas = draw2D.canvas;
        this.controls = [];

        this.mx = 0;
        this.my = 0;
        this.currentView = 'main'; // Navigation page tracking ('main' or 'showcase')

        // Visual effects registers
        this.particles = [];
        this.floatingTexts = [];

        // Load the header logo
        this.logoImg = new Image();
        this.logoImg.src = 'data/logos/starsignal.png';
        this.logoImg.onload = () => {
            this.layoutControls();
        };

        // Mouse listeners
        this.canvas.addEventListener('mousemove', (e) => {
            this.handleMouseMove(e);
        });

        this.canvas.addEventListener('mousedown', (e) => {
            this.handleMouseDown(e);
        });

        this.canvas.addEventListener('wheel', (e) => {
            this.handleWheel(e);
        }, { passive: false });

        // Use ResizeObserver on canvas wrapper for robust, stretch-free resizing
        const wrapper = this.canvas.parentElement;
        if (wrapper) {
            this.resizeObserver = new ResizeObserver(() => {
                this.draw2D.resize();
                this.layoutControls();
            });
            this.resizeObserver.observe(wrapper);
        } else {
            window.addEventListener('resize', () => {
                this.draw2D.resize();
                this.layoutControls();
            });
        }

        // Initialize continuous loop
        this.loop = this.loop.bind(this);
        requestAnimationFrame(this.loop);
    }

    addControl(control) {
        this.controls.push(control);
        this.layoutControls();
    }

    /**
     * Positions all child controls centrally or dynamically based on class types
     */
    layoutControls() {
        const W = this.draw2D.width;
        const H = this.draw2D.height;

        // 1. Position test buttons in center of page
        const buttons = this.controls.filter(c => c instanceof IButton);
        const btnW = Math.min(260, W * 0.8);
        const btnH = 50;
        const gap = 20;

        const totalH = (btnH * buttons.length) + (gap * (buttons.length - 1));
        let startY = (H - totalH) / 2;

        buttons.forEach(c => {
            c.width = btnW;
            c.height = btnH;
            c.x = (W - btnW) / 2;
            c.y = startY;
            startY += btnH + gap;
        });

        // 2. Position the INavBar and subNavBar top-left
        const navBar = this.controls.find(c => c instanceof INavBar && !c.isSubNav);
        const subNavBar = this.controls.find(c => c instanceof INavBar && c.isSubNav);

        let logoH = 40; // Default fallback height estimation
        if (this.logoImg && this.logoImg.complete && this.logoImg.naturalWidth > 0) {
            logoH = 180 * (this.logoImg.naturalHeight / this.logoImg.naturalWidth);
        }

        let currentY = 25 + logoH + 15;

        if (navBar) {
            navBar.x = 25;
            navBar.y = currentY;
            navBar.width = W - 50;
            navBar.height = 32;
            currentY += 32;
        }

        if (subNavBar) {
            subNavBar.x = 25;
            subNavBar.y = currentY;
            subNavBar.width = W - 50;
            subNavBar.height = 30;
            if (this.currentView === 'main') {
                currentY += 30 + 15;
            }
        }

        // 3. Position the IShowcaseView to fill the remaining area below the navbar
        const showcase = this.controls.find(c => c instanceof IShowcaseView);
        if (showcase) {
            let logoH = 40;
            if (this.logoImg && this.logoImg.complete && this.logoImg.naturalWidth > 0) {
                logoH = 180 * (this.logoImg.naturalHeight / this.logoImg.naturalWidth);
            }
            const navY = 25 + logoH + 15;
            const navH = 32;

            showcase.x = 25;
            showcase.y = navY + navH + 20;
            showcase.width = W - 50;
            showcase.height = H - showcase.y - 25;
        }

        // 4. Position the IFeaturesView and ISalesView below the sub-navigation bar
        const features = this.controls.find(c => c instanceof IFeaturesView);
        if (features) {
            features.x = 25;
            features.y = currentY;
            features.width = W - 50;
            features.height = features.contentHeight || (H - features.y - 25);
        }

        const sales = this.controls.find(c => c instanceof ISalesView);
        if (sales) {
            sales.x = 25;
            sales.y = currentY;
            sales.width = W - 50;
            sales.height = sales.contentHeight || (H - sales.y - 25);
        }

        const downloads = this.controls.find(c => c instanceof IDownloadsView);
        if (downloads) {
            downloads.x = 25;
            downloads.y = currentY;
            downloads.width = W - 50;
            downloads.height = downloads.contentHeight || (H - downloads.y - 25);
        }

        const videos = this.controls.find(c => c instanceof IVideosView);
        if (videos) {
            videos.x = 25;
            videos.y = currentY;
            videos.width = W - 50;
            videos.height = videos.contentHeight || (H - videos.y - 25);
        }
    }

    handleMouseMove(e) {
        const rect = this.canvas.getBoundingClientRect();
        this.mx = e.clientX - rect.left;
        this.my = e.clientY - rect.top;

        // Run updates on active children in current view
        const activeControls = this.controls.filter(c => {
            if (c instanceof IButton && this.currentView !== 'main') return false;
            if (c instanceof IShowcaseView && this.currentView !== 'showcase') return false;
            if (c instanceof INavBar && c.isSubNav && this.currentView !== 'main') return false;
            if (c instanceof IFeaturesView) {
                const subNav = this.controls.find(x => x instanceof INavBar && x.isSubNav);
                if (this.currentView !== 'main' || !subNav || subNav.activeItemText !== 'Features') return false;
            }
            if (c instanceof ISalesView) {
                const subNav = this.controls.find(x => x instanceof INavBar && x.isSubNav);
                if (this.currentView !== 'main' || !subNav || subNav.activeItemText !== 'Virtual3D') return false;
            }
            if (c instanceof IDownloadsView && this.currentView !== 'downloads') return false;
            if (c instanceof IVideosView && this.currentView !== 'videos') return false;
            return true;
        });
        activeControls.forEach(c => c.update(this.mx, this.my));

        // Shift cursor to pointer if hovering over an interactive element
        const isHovering = activeControls.some(c => c.containsPoint(this.mx, this.my));
        this.canvas.style.cursor = isHovering ? 'pointer' : 'default';
    }

    handleMouseDown(e) {
        const rect = this.canvas.getBoundingClientRect();
        this.mx = e.clientX - rect.left;
        this.my = e.clientY - rect.top;

        const activeControls = this.controls.filter(c => {
            if (c instanceof IButton && this.currentView !== 'main') return false;
            if (c instanceof IShowcaseView && this.currentView !== 'showcase') return false;
            if (c instanceof INavBar && c.isSubNav && this.currentView !== 'main') return false;
            if (c instanceof IFeaturesView) {
                const subNav = this.controls.find(x => x instanceof INavBar && x.isSubNav);
                if (this.currentView !== 'main' || !subNav || subNav.activeItemText !== 'Features') return false;
            }
            if (c instanceof ISalesView) {
                const subNav = this.controls.find(x => x instanceof INavBar && x.isSubNav);
                if (this.currentView !== 'main' || !subNav || subNav.activeItemText !== 'Virtual3D') return false;
            }
            if (c instanceof IDownloadsView && this.currentView !== 'downloads') return false;
            if (c instanceof IVideosView && this.currentView !== 'videos') return false;
            return true;
        });
        activeControls.forEach(c => {
            if (c.containsPoint(this.mx, this.my)) {
                if (c.onClick) {
                    c.onClick(this.mx, this.my);
                }
            }
        });
    }

    handleWheel(e) {
        const activeControls = this.controls.filter(c => {
            if (c instanceof IButton && this.currentView !== 'main') return false;
            if (c instanceof IShowcaseView && this.currentView !== 'showcase') return false;
            if (c instanceof INavBar && c.isSubNav && this.currentView !== 'main') return false;
            if (c instanceof IFeaturesView) {
                const subNav = this.controls.find(x => x instanceof INavBar && x.isSubNav);
                if (this.currentView !== 'main' || !subNav || subNav.activeItemText !== 'Features') return false;
            }
            if (c instanceof ISalesView) {
                const subNav = this.controls.find(x => x instanceof INavBar && x.isSubNav);
                if (this.currentView !== 'main' || !subNav || subNav.activeItemText !== 'Virtual3D') return false;
            }
            if (c instanceof IDownloadsView && this.currentView !== 'downloads') return false;
            if (c instanceof IVideosView && this.currentView !== 'videos') return false;
            return true;
        });
        activeControls.forEach(c => {
            if (c.onWheel && c.containsPoint(this.mx, this.my)) {
                c.onWheel(e);
            }
        });
    }

    /**
     * Creates a decorative floating bubble text.
     */
    spawnFloatingText(str, x, y) {
        this.floatingTexts.push({
            text: str,
            x: x,
            y: y,
            vy: -1.2 - Math.random() * 0.8,
            alpha: 1.0
        });
    }

    /**
     * Launches a dynamic burst of sparks.
     */
    spawnSparks(x, y, color) {
        const sparksCount = 15 + Math.floor(Math.random() * 10);
        for (let i = 0; i < sparksCount; i++) {
            const angle = Math.random() * Math.PI * 2;
            const velocity = 1.5 + Math.random() * 3.5;
            this.particles.push({
                x: x,
                y: y,
                vx: Math.cos(angle) * velocity,
                vy: Math.sin(angle) * velocity - 0.5,
                alpha: 1.0,
                color: color,
                radius: 1.5 + Math.random() * 2.0,
                decay: 0.02 + Math.random() * 0.02
            });
        }
    }

    loop() {
        // Find target view content height and resize if changed
        let targetH = window.innerHeight;
        
        // Find current view controls to see if they define contentHeight
        const subNav = this.controls.find(x => x instanceof INavBar && x.isSubNav);
        let activeComponent = null;
        if (this.currentView === 'downloads') {
            activeComponent = this.controls.find(c => c instanceof IDownloadsView);
        } else if (this.currentView === 'videos') {
            activeComponent = this.controls.find(c => c instanceof IVideosView);
        } else if (this.currentView === 'main' && subNav) {
            if (subNav.activeItemText === 'Features') {
                activeComponent = this.controls.find(c => c instanceof IFeaturesView);
            } else if (subNav.activeItemText === 'Virtual3D') {
                activeComponent = this.controls.find(c => c instanceof ISalesView);
            }
        }

        if (activeComponent && activeComponent.contentHeight) {
            // contentHeight starts from activeComponent.y which is below the navbars
            const estimatedH = activeComponent.y + activeComponent.contentHeight + 50;
            targetH = Math.max(window.innerHeight, estimatedH);
        }

        const rect = this.canvas.getBoundingClientRect();
        if (Math.abs(rect.height - targetH) > 2) {
            this.canvas.style.height = targetH + 'px';
            this.draw2D.resize();
            this.layoutControls();
        }

        // Runs ClearBG on Draw2D with requested #1a1a1a
        this.draw2D.ClearBG('#1a1a1a');

        // Draw the top-left logo image
        if (this.logoImg.complete && this.logoImg.naturalWidth > 0) {
            const destW = 180;
            const destH = destW * (this.logoImg.naturalHeight / this.logoImg.naturalWidth);
            this.draw2D.ctx.drawImage(this.logoImg, 25, 25, destW, destH);
        }

        // Update and draw registered active Controls for the current view
        const activeControls = this.controls.filter(c => {
            if (c instanceof IButton && this.currentView !== 'main') return false;
            if (c instanceof IShowcaseView && this.currentView !== 'showcase') return false;
            if (c instanceof INavBar && c.isSubNav && this.currentView !== 'main') return false;
            if (c instanceof IFeaturesView) {
                const subNav = this.controls.find(x => x instanceof INavBar && x.isSubNav);
                if (this.currentView !== 'main' || !subNav || subNav.activeItemText !== 'Features') return false;
            }
            if (c instanceof ISalesView) {
                const subNav = this.controls.find(x => x instanceof INavBar && x.isSubNav);
                if (this.currentView !== 'main' || !subNav || subNav.activeItemText !== 'Virtual3D') return false;
            }
            if (c instanceof IDownloadsView && this.currentView !== 'downloads') return false;
            if (c instanceof IVideosView && this.currentView !== 'videos') return false;
            return true;
        });
        activeControls.forEach(c => {
            c.update(this.mx, this.my);
            c.draw(this.draw2D);
        });

        // Render visual overlays (particles and drifting texts)
        this.renderVisuals();

        requestAnimationFrame(this.loop);
    }

    /**
     * Animates floating labels and spark particles.
     */
    renderVisuals() {
        const ctx = this.draw2D.ctx;

        // Update/draw particles
        this.particles.forEach((p, idx) => {
            p.x += p.vx;
            p.y += p.vy;
            p.alpha -= p.decay;

            if (p.alpha <= 0) {
                this.particles.splice(idx, 1);
            } else {
                ctx.save();
                ctx.globalAlpha = p.alpha;
                ctx.beginPath();
                ctx.arc(p.x, p.y, p.radius, 0, Math.PI * 2);
                ctx.fillStyle = p.color;
                ctx.shadowColor = p.color;
                ctx.shadowBlur = 8;
                ctx.fill();
                ctx.restore();
            }
        });

        // Update/draw text labels
        this.floatingTexts.forEach((t, idx) => {
            t.y += t.vy;
            t.alpha -= 0.02;

            if (t.alpha <= 0) {
                this.floatingTexts.splice(idx, 1);
            } else {
                this.draw2D.text(
                    t.text,
                    t.x,
                    t.y,
                    'bold 11px var(--font-sans)',
                    `rgba(255, 255, 255, ${t.alpha})`
                );
            }
        });
    }
}

/**
 * ----------------------------------------------------
 * Setup & Testing
 * ----------------------------------------------------
 */

// Instantiate core classes
const draw2D = new Draw2D('gui-canvas');
const webUI = new WebUI('gui-canvas', draw2D);

// Load the subnav icon image
window.subnavIcon = new Image();
window.subnavIcon.src = 'data/logos/virtual3d_icon.png';
window.subnavIcon.onload = () => {
    webUI.layoutControls();
};

// Instantiate and register navigation bar top-left with view routing callback
const navBar = new INavBar(0, 0, 100, 100, ['Virtual3D', 'Virtual3D Showcase', 'Downloads', 'Videos'], (pageName) => {
    // Stop playing video when leaving page
    const videosCtrl = webUI.controls.find(c => c instanceof IVideosView);
    if (videosCtrl) {
        videosCtrl.cleanup();
    }

    if (pageName === 'Virtual3D') {
        webUI.currentView = 'main';
    } else if (pageName === 'Virtual3D Showcase') {
        webUI.currentView = 'showcase';
    } else if (pageName === 'Downloads') {
        webUI.currentView = 'downloads';
    } else if (pageName === 'Videos') {
        webUI.currentView = 'videos';
    }
});
webUI.addControl(navBar);

// Instantiate and register sub navigation bar
const subNavBar = new INavBar(0, 0, 100, 100, ['Virtual3D', 'Features', 'Pricing', 'Demos', 'Plans'], (subPageName) => {
    // No click effects on subnav selection
}, true);
webUI.addControl(subNavBar);

// Instantiate and register the showcase view
const showcaseView = new IShowcaseView(0, 0, 100, 100);
webUI.addControl(showcaseView);

// Instantiate and register the features view
const featuresView = new IFeaturesView(0, 0, 100, 100, featuresText);
webUI.addControl(featuresView);

// Instantiate and register the sales view
const salesView = new ISalesView(0, 0, 100, 100);
webUI.addControl(salesView);

// Instantiate and register the downloads view
const downloadsView = new IDownloadsView(0, 0, 100, 100);
webUI.addControl(downloadsView);

// Instantiate and register the videos view
const videosView = new IVideosView(0, 0, 100, 100);
webUI.addControl(videosView);


// Instantiating the buttons

