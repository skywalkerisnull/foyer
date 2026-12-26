using Microsoft.Playwright;

namespace Prospera.EndToEndTests;

/// <summary>Scripts that look at the page a browser has open. <see cref="TooWide"/> and <see cref="TooSmall"/> give what is wrong with it.</summary>
internal static class Checks
{
    /// <summary>Waits until every figure is there: a page may open before them.</summary>
    public static Task FiguresAsync(this IPage page) => Assertions.Expect(page.Locator("[data-later]")).ToHaveCountAsync(0);

    public const string OpenEverything = "document.querySelectorAll('main details').forEach(d => d.open = true)";
    public const string CloseEverything = "document.querySelectorAll('main details').forEach(d => d.open = false)";

    /// <summary>Leaves the first ten of each table's rows, and of each list's items.</summary>
    public const string Shorten = "document.querySelectorAll('main :is(tbody, ul, ol)').forEach(all => [...all.children].slice(10).forEach(one => one.remove()))";

    /// <summary>The page if it is wider than the window, and each control that sticks out of its column, form or panel.</summary>
    public const string TooWide = """
        () => {
            const found = document.documentElement.scrollWidth > innerWidth ? [`the page is ${document.documentElement.scrollWidth} wide, with ${[...document.querySelectorAll('body *')]
                .filter(e => e.checkVisibility() && e.getBoundingClientRect().right > innerWidth).map(e => e.tagName + '.' + e.classList).slice(0, 5)}`] : [];
            for (const control of document.querySelectorAll('main :is(input, select, textarea):not([type=hidden], .visually-hidden)')) {
                if (!control.checkVisibility()) continue;
                const box = control.getBoundingClientRect();
                for (let around = control.parentElement; around; around = around.parentElement) {
                    if (!around.matches('.field, .reveal-body, .panel, main')) continue;
                    const edge = around.getBoundingClientRect();
                    if (box.left < edge.left - 1 || box.right > edge.right + 1) {
                        found.push(`${control.name || control.id} sticks out of ${around.className || 'main'}`);
                        break;
                    }
                }
            }
            return found;
        }
        """;

    /// <summary>Each chart that shows no tooltip with a pointer over it, or one that leaves the screen or its words out.</summary>
    public const string NoTooltip = """
        () => {
            const found = [], tip = document.querySelector('.chart-tip');
            const move = (to, x, y) => to.dispatchEvent(new PointerEvent('pointermove', { bubbles: true, pointerType: 'mouse', clientX: x, clientY: y }));
            for (const chart of document.querySelectorAll('main svg[role=img]')) {
                if (!chart.checkVisibility()) continue;
                chart.scrollIntoView({ block: 'center', behavior: 'instant' });
                const box = chart.getBoundingClientRect(), name = chart.getAttribute('aria-label') ?? chart.querySelector('title').textContent;
                for (const part of [.02, .5, .98]) {
                    move(document.body, 0, 0);
                    move(chart, box.left + box.width * part, box.top + box.height / 2);
                    const at = tip?.getBoundingClientRect();
                    if (!tip || tip.hidden || !/\$/.test(tip.querySelector('.chart-tip-value')?.textContent)) found.push(`no tooltip: ${name}`);
                    else if (at.left < 0 || at.right > innerWidth || at.top < 0 || at.bottom > innerHeight) found.push(`tooltip off the screen: ${name}`);
                }
            }
            move(document.body, 0, 0);
            return found;
        }
        """;

    /// <summary>What a finger can't reliably hit: anything to press less than 44 px high or wide, except a link within a sentence.</summary>
    public const string TooSmall = """
        () => {
            // Words lead into it or go on after it. One that follows a full stop is a sentence of its own.
            const withinSentence = link => {
                if (getComputedStyle(link).display !== 'inline') return false;
                const text = node => node?.nodeType === Node.TEXT_NODE ? node.data.trim() : '';
                let part = link;
                while (!text(part.previousSibling) && !text(part.nextSibling) && getComputedStyle(part.parentElement).display === 'inline') part = part.parentElement;
                return /[\p{L},:]$/u.test(text(part.previousSibling)) || /^[\p{L},]/u.test(text(part.nextSibling));
            };
            const found = new Map();
            for (const target of document.querySelectorAll('a[href], button, summary, select, textarea, input:not([type=hidden])')) {
                if (!target.checkVisibility({ visibilityProperty: true }) || target.closest('.visually-hidden, .skip')) continue;
                // A tick box is pressed by its label.
                const box = (target.matches('[type=checkbox], [type=radio]') ? target.closest('label') ?? target : target).getBoundingClientRect();
                if (box.height >= 43.5 && box.width >= 43.5 || target.matches('a') && withinSentence(target)) continue;
                const where = target.closest('[class]:not(a, button, summary)');
                const kind = `${target.tagName.toLowerCase()}.${target.className} in ${where?.tagName.toLowerCase()}.${where?.className}`;
                // One of each kind is enough to go on.
                if (!found.has(kind)) found.set(kind, `${kind}, such as "${target.textContent.trim().slice(0, 40)}" at ${Math.round(box.width)}x${Math.round(box.height)}`);
            }
            return [...found.values()];
        }
        """;
}
