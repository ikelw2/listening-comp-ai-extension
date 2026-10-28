export interface ExtractedArticle {
  url: string;
  title: string;
  paragraphs: string[];
  /** Which strategy found the text: a semantic container, paragraph density, or the whole page. */
  source: 'article' | 'density' | 'body';
}

/**
 * Runs inside the news page via chrome.scripting.executeScript({ func }).
 * Chrome serializes the function's source, so it must be self-contained:
 * no imports and no references to anything outside its own body.
 */
export function extractArticle(): ExtractedArticle {
  // Class-name fragments of page furniture, matched case-insensitively.
  // "summary" covers editorial or AI summary boxes, which aren't read aloud.
  const EXCLUDED_CLASSES = [
    'share', 'social', 'related', 'comment', 'advert', 'banner', 'subscribe', 'tags',
    'footer', 'emoji', 'reaction', 'toolbar', 'summary',
  ];
  const EXCLUDE = [
    'nav', 'aside', 'footer', 'form', 'figure', 'figcaption', 'script', 'style', 'noscript',
    'template', 'button', 'select', 'iframe', 'svg',
    '[role="navigation"]', '[role="complementary"]', '[role="contentinfo"]', '[aria-hidden="true"]',
    ...EXCLUDED_CLASSES.map((c) => `[class*="${c}" i]`),
  ].join(',');
  const TEXT_TAGS = new Set(['P', 'H1', 'H2', 'H3', 'H4', 'H5', 'H6', 'LI', 'BLOCKQUOTE', 'PRE', 'DD']);
  const BLOCK_CHILD = 'p,div,section,article,ul,ol,table,blockquote,h1,h2,h3,h4,h5,h6,pre,dl';
  const MIN_ARTICLE_CHARS = 400;

  const clean = (s: string) => s.replace(/\s+/g, ' ').trim();

  const isHidden = (el: Element) => {
    if (el.getClientRects().length === 0) return true;
    const style = getComputedStyle(el);
    return style.visibility === 'hidden' || style.display === 'none';
  };

  // Mostly-link blocks are menus, "read also" lists, and tag clouds.
  const isLinkList = (el: Element, textLength: number) => {
    let linkChars = 0;
    el.querySelectorAll('a').forEach((a) => (linkChars += clean(a.textContent ?? '').length));
    return textLength > 0 && linkChars / textLength > 0.6;
  };

  // A div used as a paragraph: it has its own text and no block children.
  const isTextDiv = (el: Element) =>
    (el.tagName === 'DIV' || el.tagName === 'SECTION' || el.tagName === 'SPAN') &&
    !el.querySelector(BLOCK_CHILD) &&
    Array.from(el.childNodes).some((n) => n.nodeType === Node.TEXT_NODE && clean(n.textContent ?? '') !== '');

  // A block's text without its excluded parts, e.g. a list item that only wraps a share button.
  const blockText = (el: Element) => {
    if (!el.querySelector(EXCLUDE)) return clean((el as HTMLElement).innerText ?? el.textContent ?? '');
    const copy = el.cloneNode(true) as Element;
    copy.querySelectorAll(EXCLUDE).forEach((n) => n.remove());
    return clean(copy.textContent ?? '');
  };

  const collect = (root: Element): string[] => {
    const out: string[] = [];
    const walk = (el: Element) => {
      if (el !== root && el.matches(EXCLUDE)) return;
      if (isHidden(el)) return;
      if (TEXT_TAGS.has(el.tagName) || isTextDiv(el)) {
        const text = blockText(el);
        // Needs at least one letter: drops counters, emoji, and stray punctuation.
        if (/\p{L}/u.test(text) && text.length > 1 && !isLinkList(el, text.length)) out.push(text);
        return;
      }
      // Inline "read also" cards: a link plus a date or caption. Skip the whole card.
      const text = clean((el as HTMLElement).innerText ?? el.textContent ?? '');
      if (el !== root && text.length < 1000 && isLinkList(el, text.length)) return;
      for (const child of Array.from(el.children)) walk(child);
    };
    walk(root);
    // Drop exact repeats (e.g. a lead shown twice for layout).
    return out.filter((p, i) => out.indexOf(p) === i);
  };

  const length = (ps: string[]) => ps.reduce((n, p) => n + p.length, 0);

  // 1. Semantic containers. Pick the one holding the most paragraph text.
  let best: string[] = [];
  const containers = document.querySelectorAll(
    'article, [itemprop="articleBody"], [class*="article__body"], [class*="article-body"], main, [role="main"]',
  );
  for (const c of Array.from(containers)) {
    const ps = collect(c);
    if (length(ps) > length(best)) best = ps;
  }

  // The headline often sits outside the body container.
  const withHeadline = (ps: string[]) => {
    const h1 = document.querySelector('h1');
    const headline = h1 ? clean((h1 as HTMLElement).innerText) : '';
    return headline && !ps.includes(headline) ? [headline, ...ps] : ps;
  };

  const result = (paragraphs: string[], source: ExtractedArticle['source']): ExtractedArticle => ({
    url: location.href,
    title: document.title,
    paragraphs: withHeadline(paragraphs),
    source,
  });

  if (length(best) >= MIN_ARTICLE_CHARS) return result(best, 'article');

  // 2. Paragraph density: the element whose <p> children hold the most text.
  const scores = new Map<Element, number>();
  document.querySelectorAll('p').forEach((p) => {
    const parent = p.parentElement;
    if (!parent || p.closest(EXCLUDE)) return;
    const n = clean(p.textContent ?? '').length;
    scores.set(parent, (scores.get(parent) ?? 0) + n);
    if (parent.parentElement) scores.set(parent.parentElement, (scores.get(parent.parentElement) ?? 0) + n / 2);
  });
  let densest: Element | null = null;
  for (const [el, score] of scores) if (!densest || score > scores.get(densest)!) densest = el;
  if (densest) {
    const ps = collect(densest);
    if (length(ps) >= MIN_ARTICLE_CHARS) return result(ps, 'density');
  }

  // 3. Whatever the page has.
  return result(collect(document.body), 'body');
}
