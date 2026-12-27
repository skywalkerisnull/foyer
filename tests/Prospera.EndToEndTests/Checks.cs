using Microsoft.Playwright;

namespace Prospera.EndToEndTests;

/// <summary>Scripts that look at the page a browser has open. <see cref="TooWide"/> and <see cref="TooSmall"/> give what is wrong with it. Foyer's page scrolls within #main.</summary>
internal static class Checks
{
    /// <summary>Waits until every figure is there: a page may open before them.</summary>
    public static Task FiguresAsync(this IPage page) => Assertions.Expect(page.Locator("[data-later]")).ToHaveCountAsync(0);

    /// <summary>Opens a panel by the words of its link, and waits for it. Without scripts it is a page.</summary>
    public static async Task OpenPanelAsync(this IPage page, string link, bool javaScript = true)
    {
        await page.Locator("main a, #over a").Filter(new() { HasText = link }).Locator("visible=true").First.ClickAsync();
        await Assertions.Expect(page.Locator(javaScript ? "#over[open] #panel[data-kind]" : "main #panel")).ToBeVisibleAsync();
    }

    public const string OpenEverything = "document.querySelectorAll(':is(main, #over) details').forEach(d => d.open = true)";
    public const string CloseEverything = "document.querySelectorAll(':is(main, #over) details').forEach(d => d.open = false)";

    /// <summary>Opens each popover in turn: any that leaves the window, or whose button isn't beside it.</summary>
    public const string PopoverOff = """
        async () => {
            const found = [];
            for (const button of document.querySelectorAll('[popovertarget]')) {
                if (!button.checkVisibility()) continue;
                if (document.getElementById('over').open && !button.closest('#over')) continue;
                const name = button.getAttribute('aria-label') ?? button.textContent.trim(), pop = document.getElementById(button.getAttribute('popovertarget'));
                button.scrollIntoView({ block: 'center', behavior: 'instant' });
                button.click();
                await new Promise(done => setTimeout(done, 50));
                const box = pop.getBoundingClientRect(), from = button.getBoundingClientRect();
                if (!pop.matches(':popover-open')) found.push(`doesn't open: ${name}`);
                else if (box.left < 0 || box.right > innerWidth || box.top < 0 || box.bottom > innerHeight) found.push(`leaves the window: ${name}`);
                else if (Math.min(Math.abs(box.top - from.bottom), Math.abs(from.top - box.bottom)) > 20) found.push(`isn't beside its button: ${name}`);
                pop.hidePopover();
            }
            return found;
        }
        """;

    /// <summary>Leaves the first ten of each table's rows, and of each list's items.</summary>
    public const string Shorten = "document.querySelectorAll(':is(main, #over) :is(tbody, ul, ol)').forEach(all => [...all.children].slice(10).forEach(one => one.remove()))";

    /// <summary>The page if it is wider than the window, and each control that sticks out of its column, form or panel.</summary>
    public const string TooWide = """
        () => {
            const main = document.getElementById('main');
            if (!main) return [`it isn't a page: ${document.body.innerText.slice(0, 200)}`];
            const wide = Math.max(document.documentElement.scrollWidth, main.scrollWidth + innerWidth - main.clientWidth);
            const found = wide > innerWidth ? [`the page is ${wide} wide, with ${[...document.querySelectorAll('body *')]
                .filter(e => e.checkVisibility() && e.getBoundingClientRect().right > innerWidth).map(e => e.tagName + '.' + e.classList).slice(0, 5)}`] : [];
            for (const control of document.querySelectorAll(':is(main, #over) :is(input, select, textarea):not([type=hidden], .visually-hidden)')) {
                if (!control.checkVisibility()) continue;
                const box = control.getBoundingClientRect();
                for (let around = control.parentElement; around; around = around.parentElement) {
                    if (!around.matches('.field, .reveal-body, .panel, .sheet, #panel, main')) continue;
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
            const found = [];
            const move = (to, x, y) => to.dispatchEvent(new PointerEvent('pointermove', { bubbles: true, pointerType: 'mouse', clientX: x, clientY: y }));
            for (const chart of document.querySelectorAll(':is(main, #over) svg[role=img]')) {
                if (!chart.checkVisibility()) continue;
                chart.scrollIntoView({ block: 'center', behavior: 'instant' });
                const box = chart.getBoundingClientRect(), name = chart.getAttribute('aria-label') ?? chart.querySelector('title').textContent;
                for (const part of [.02, .5, .98]) {
                    move(document.body, 0, 0);
                    move(chart, box.left + box.width * part, box.top + box.height / 2);
                    const tip = document.querySelector('.chart-tip'), at = tip?.getBoundingClientRect(); // a panel that opens takes the last one's away
                    if (!tip || tip.hidden || !/\$/.test(tip.querySelector('.chart-tip-value')?.textContent)) found.push(`no tooltip at ${part}, only "${tip?.hidden ? '' : tip?.textContent}": ${name}`);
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
                if (document.getElementById('over')?.open && !target.closest('#over')) continue; // the page behind can't be pressed
                if (!target.closest('main, #over')) continue; // the frame is Foyer's
                if (!target.checkVisibility({ visibilityProperty: true }) || target.closest('.visually-hidden, .skip')) continue;
                // A tick box is pressed by its label.
                const box = (target.matches('[type=checkbox], [type=radio]') ? target.closest('label') ?? target : target).getBoundingClientRect();
                // A row's link is laid over the whole row.
                const over = getComputedStyle(target, '::after');
                if (over.position === 'absolute' && over.content !== 'none') [box.width, box.height] = [Math.max(box.width, parseFloat(over.width)), Math.max(box.height, parseFloat(over.height))];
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
