using Feeding.Contracts.V1;
using Feeding.Module.Tests;
using Feeding.Module.Tests.Api;
using static Microsoft.Playwright.Assertions;

namespace Feeding.Module.EndToEndTests;

public class MedicinesJourneyTests(Containers containers, Browsers browsers) : Journey(containers, browsers)
{
    /// <summary>With several children each page says whose it is, and nothing runs off it: names and limits are long here on purpose.</summary>
    [Theory, InlineData(390, false), InlineData(390, true), InlineData(1440, false), InlineData(1440, true)]
    public async Task With_several_children_every_page_of_medicines_says_whose_it_is(int width, bool dark)
    {
        await using var app = await FeedingApp.StartAsync(Containers);
        using var api = await app.ApiAsync();
        await api.PutAsync<Baby>("baby", new Baby { Name = "Wren" });
        async Task<int> ChildAsync(string name) => (await api.PostAsync<Baby>("babies", new Baby { Name = name, ClientId = Rest.NewId() })).Id;
        var (jay, _) = (await ChildAsync("Maximiliana-Rose"), await ChildAsync("Robin"));
        async Task<Medicine> AddAsync(string name, int hours, string also) => await api.PostAsync<Medicine>($"medicines?baby_id=1{also}", new Medicine { Name = name, IntervalHours = hours, MaxDoses = 4, PeriodHours = 24, Active = true, Notes = "With food" });
        var both = await AddAsync("Panadol", 4, $"&also_baby_ids={jay}");
        var stopped = await AddAsync("Infacol colic relief drops", 4, $"&also_baby_ids={jay}");
        await AddAsync("Vitamin D", 20, "");
        await AddAsync("Nurofen for Children", 6, "");
        var theirs = await api.GetAsync<Medicine>($"medicines/{both.Id}?baby_id={jay}");
        (theirs.ForBaby.IntervalHours, theirs.ForBaby.MaxDoses, theirs.ForBaby.PeriodHours, theirs.ForBaby.Notes) = (6, 3, 24, "Half a dose, as the doctor said in December");
        await api.PutAsync<Medicine>($"medicines/{both.Id}?baby_id={jay}", theirs);
        var off = await api.GetAsync<Medicine>($"medicines/{stopped.Id}?baby_id={jay}");
        off.Active = false;
        await api.PutAsync<Medicine>($"medicines/{stopped.Id}?baby_id={jay}", off);
        await api.PostAsync<Dose>($"doses?baby_id={jay}", new Dose { MedicineId = both.Id, Time = Rest.Ago(5) });

        await using var visit = await Visit.StartAsync(Browsers, app, true, width, dark);
        var page = visit.Page;
        // All of a page in one picture.
        await page.SetViewportSizeAsync(width, 1700);
        var way = $"{width}-{(dark ? "dark" : "light")}";
        async Task SeeAsync(string name, string path)
        {
            await page.GotoAsync($"{app.Address}feeding/{path}{(path.Contains('?') ? '&' : '?')}baby={jay}");
            await Expect(page.Locator("#main :is(.lead, .kids [aria-current])").First).ToContainTextAsync("Maximiliana-Rose");
            await visit.LooksRightAsync($"med-{name}-{way}");
            await ApartAsync(name);
        }

        // LooksRightAsync sees what runs off the side, not one thing lying on another.
        async Task ApartAsync(string name) => Assert.Equal([], (await page.EvaluateAsync<string[]>("""
            () => {
              const main = document.getElementById('main'), out = [], seen = [...main.querySelectorAll('a, button, summary, h1, .lead, .kids, #live-count')].filter(e => e.checkVisibility() && !e.closest('dialog'));
              const box = e => e.getBoundingClientRect(), says = e => e.innerText.trim().slice(0, 40);
              // Less and more start where what they're for does: the shell has had a list called "steps" too.
              for (const row of main.querySelectorAll('.steps')) if (row.checkVisibility() && Math.abs(box(row.firstElementChild).left - box(row.parentElement).left) > 1) out.push(`${says(row.parentElement)} isn't in line`);
              seen.forEach((a, i) => {
                const p = box(a), card = a.closest('section'), s = card && getComputedStyle(card);
                if (p.top < box(main).top) out.push(`${says(a)} is over the top bar`);
                if (card && p.right > box(card).right - parseFloat(s.paddingRight) + 1) out.push(`${says(a)} runs past its card`);
                for (const b of seen.slice(i + 1)) {
                  const q = box(b), wide = Math.min(p.right, q.right) - Math.max(p.left, q.left), high = Math.min(p.bottom, q.bottom) - Math.max(p.top, q.top);
                  if (!a.contains(b) && !b.contains(a) && high > 1 && wide > -4) out.push(`${says(a)} and ${says(b)} touch`);
                }
              });
              return out;
            }
            """)).Select(w => $"{name}: {w}"));

        await SeeAsync("list", "medicines");
        await page.GetByText("Rules and doses").First.ClickAsync();
        foreach (var other in await page.GetByText("Rules and doses").AllAsync()) if (!await other.EvaluateAsync<bool>("s => s.parentElement.open")) await other.ClickAsync();
        await visit.LooksRightAsync($"med-list-open-{way}");
        await ApartAsync("list-open");
        await SeeAsync("own", $"medicines/{both.Id}");
        await SeeAsync("unsaid", $"medicines/{both.Id + 3}");
        await SeeAsync("new", "medicines/new");
        await SeeAsync("vitamin-d", "vitamin-d");
        await SeeAsync("dose", $"log/dose?medicine={both.Id}");
        await page.GetByRole(Microsoft.Playwright.AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        await Expect(page.Locator("#sure-error")).ToContainTextAsync("For Maximiliana-Rose: There's another dose");
        await visit.LooksRightAsync($"med-dose-sure-{way}");
        // From the list it opens over the page, which must say so itself.
        await SeeAsync("list-again", "medicines");
        await page.GetByRole(Microsoft.Playwright.AriaRole.Link, new() { Name = "Give Panadol" }).ClickAsync();
        await Expect(page.Locator("dialog.fd-sheet")).ToContainTextAsync("Maximiliana-Rose");
        await visit.LooksRightAsync($"med-dose-sheet-{way}");
    }
}
