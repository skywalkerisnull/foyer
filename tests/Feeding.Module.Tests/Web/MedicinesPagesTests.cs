using System.Net;
using Feeding.Contracts.V1;
using Feeding.Module.Tests.Api;

namespace Feeding.Module.Tests.Web;

public class MedicinesPagesTests(Containers containers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<(FeedingApp App, HttpClient Browser, HttpClient Api)> OpenAsync()
    {
        var app = await FeedingApp.StartAsync(containers, null, "--Home:TimeZone=Australia/Sydney");
        return (app, await app.SignInAsync("sam"), await app.ApiAsync());
    }

    private static async Task<Medicine[]> AllAsync(HttpClient api) => [.. (await api.GetAsync<ListMedicinesResponse>("medicines")).Medicines];

    [Fact]
    public async Task More_leads_to_every_page()
    {
        var (app, browser, _) = await OpenAsync();
        await using var __ = app;
        var more = await browser.PageAsync("/feeding/more");
        foreach (var path in (string[])["medicines", "vitamin-d", "sleep", "observations", "formula"])
        {
            Assert.Contains($"href=\"/feeding/{path}\"", more);
            // Its tab stays lit there.
            Assert.Matches("<a[^>]*href=\"/feeding/more\"[^>]*aria-current=\"page\"|<a[^>]*aria-current=\"page\"[^>]*href=\"/feeding/more\"", await browser.PageAsync("/feeding/" + path));
        }
    }

    [Fact]
    public async Task A_medicine_is_added_changed_and_stopped()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var blank = await browser.PageAsync("/feeding/medicines/new");
        using (var refused = await browser.SubmitAsync(blank, "medicine", ("name", " "), ("interval_hours", "often"), ("max_doses", "4"), ("period_hours", "")))
        {
            var html = await refused.Content.ReadAsStringAsync(Ct);
            Assert.Matches("id=\"interval_hours-error\"[^>]*>Enter a whole number", html);
        }

        using (var refused = await browser.SubmitAsync(blank, "medicine", ("name", " "), ("max_doses", "4"), ("period_hours", "")))
        {
            var html = await refused.Content.ReadAsStringAsync(Ct);
            Assert.Matches("id=\"name-error\"[^>]*>Enter a name", html);
            Assert.Matches("id=\"period_hours-error\"[^>]*>Say in how many hours", html);
        }

        using var added = await browser.SubmitAsync(blank, "medicine", ("name", "Panadol"), ("interval_hours", "4"), ("max_doses", "4"), ("period_hours", "24"), ("notes", "3 mL\r\nwith food"));
        Assert.Equal(HttpStatusCode.Redirect, added.StatusCode);
        var made = Assert.Single(await AllAsync(api));
        Assert.Equal(("Panadol", 4, 4, 24, "3 mL\nwith food", true), (made.Name, made.IntervalHours, made.MaxDoses, made.PeriodHours, made.Notes, made.Active));
        var list = Browsing.Words(await browser.PageAsync("/feeding/medicines"));
        Assert.Contains("At least 4h apart, at most 4 in 24h", list);
        Assert.Contains("May be given now", list);

        // No longer given: the box is simply not ticked.
        using (await browser.SubmitAsync(await browser.PageAsync($"/feeding/medicines/{made.Id}"), "medicine", ("active", null), ("max_doses", ""), ("period_hours", ""))) { }
        made = Assert.Single(await AllAsync(api));
        Assert.Equal((false, false, false), (made.Active, made.HasMaxDoses, made.HasPeriodHours));
        list = Browsing.Words(await browser.PageAsync("/feeding/medicines"));
        Assert.Contains("No longer given", list);
        Assert.DoesNotContain("May be given now", list);
    }

    [Fact]
    public async Task A_change_made_meanwhile_is_shown_beside_yours()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var made = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Panadol", IntervalHours = 4, Active = true });
        var page = await browser.PageAsync($"/feeding/medicines/{made.Id}");
        made.IntervalHours = 6;
        await api.PutAsync<Medicine>($"medicines/{made.Id}", made);
        using var refused = await browser.SubmitAsync(page, "medicine", ("name", "Paracetamol"));
        var html = await refused.Content.ReadAsStringAsync(Ct);
        Assert.Contains("changed while you had it open", Browsing.Words(html));
        Assert.Contains("At least 6h apart", Browsing.Words(html));
        Assert.Equal(("Panadol", 6), Assert.Single(await AllAsync(api)) is var m ? (m.Name, m.IntervalHours) : default);
        // Only the name was changed here, so only that is put in place of theirs.
        using (await browser.SubmitAsync(html, "medicine")) { }
        Assert.Equal(("Paracetamol", 6), Assert.Single(await AllAsync(api)) is var n ? (n.Name, n.IntervalHours) : default);
    }

    [Fact]
    public async Task A_new_one_has_no_rules_until_theyre_typed()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        using var refused = await browser.SubmitAsync(await browser.PageAsync("/feeding/medicines/new"), "medicine", ("name", "Nurofen"));
        Assert.Matches("id=\"interval_hours-error\"[^>]*>Use 1 to 744", await refused.Content.ReadAsStringAsync(Ct));
        Assert.Empty(await AllAsync(api));
    }

    [Fact]
    public async Task An_early_dose_is_asked_about_before_its_recorded()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var made = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Panadol", IntervalHours = 4, MaxDoses = 1, PeriodHours = 24, Active = true });
        // Open since before someone else gave it.
        var page = await browser.PageAsync("/feeding/log/dose");
        await api.PostAsync<Dose>("doses", new Dose { MedicineId = made.Id, Time = Rest.Ago(1) });
        string html;
        using (var asked = await browser.SubmitAsync(page, "log-dose")) html = await asked.Content.ReadAsStringAsync(Ct);
        var words = Browsing.Words(html);
        Assert.Contains("There's another dose at", words);
        Assert.Contains("needs 4h between doses. That makes 2 in 24h, and the most is 1. Nothing has been recorded.", words);
        Assert.Single((await api.GetAsync<ListDosesResponse>("doses")).Doses);
        // A yes is to that dose and not to another.
        var sure = System.Text.RegularExpressions.Regex.Match(html, "name=\"sure\" value=\"([^\"]+)\"").Groups[1].Value;
        using (var other = await browser.SubmitAsync(html, "log-dose", ("sure", sure), ("time", "00:01"))) Assert.Contains("Nothing has been recorded", Browsing.Words(await other.Content.ReadAsStringAsync(Ct)));
        using (await browser.SubmitAsync(html, "log-dose", ("sure", sure))) { }
        Assert.Equal(2, (await api.GetAsync<ListDosesResponse>("doses")).Doses.Count);
    }

    [Fact]
    public async Task One_moved_too_near_another_is_asked_about_before_its_changed()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var made = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Panadol", IntervalHours = 4, Active = true });
        await api.PostAsync<Dose>("doses", new Dose { MedicineId = made.Id, Time = Rest.Ago(30) });
        var dose = await api.PostAsync<Dose>("doses", new Dose { MedicineId = made.Id, Time = Rest.Ago(20) });
        var near = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow.AddHours(-29), TimeZoneInfo.FindSystemTimeZoneById("Australia/Sydney"));
        (string, string?)[] moved = [("date", $"{near:yyyy-MM-dd}"), ("time", $"{near:HH:mm}")];
        var page = await browser.PageAsync($"/feeding/timeline/dose/{dose.Id}");
        string html;
        using (var asked = await browser.SubmitAsync(page, "log-dose", moved)) html = await asked.Content.ReadAsStringAsync(Ct);
        var words = Browsing.Words(html);
        Assert.Contains("There's another dose at", words);
        Assert.Contains("Nothing has been changed.", words);
        Assert.Equal(dose.Time, (await api.GetAsync<Dose>($"doses/{dose.Id}")).Time);
        var sure = System.Text.RegularExpressions.Regex.Match(html, "name=\"sure\" value=\"([^\"]+)\"").Groups[1].Value;
        using (await browser.SubmitAsync(html, "log-dose", ("sure", sure))) { }
        Assert.NotEqual(dose.Time, (await api.GetAsync<Dose>($"doses/{dose.Id}")).Time);
        // Its notes alone ask nothing.
        page = await browser.PageAsync($"/feeding/timeline/dose/{dose.Id}");
        using (await browser.SubmitAsync(page, "log-dose", ("notes", "Half spat out"))) { }
        Assert.Equal("Half spat out", (await api.GetAsync<Dose>($"doses/{dose.Id}")).Notes);
    }

    [Fact]
    public async Task What_an_open_form_asks_again_is_whether_each_may_be_given_and_no_form()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var made = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Panadol", IntervalHours = 4, Active = true });
        var id = Rest.NewId();
        Assert.Contains("May be given now", await browser.PageAsync("/feeding/medicines/states"));
        await api.PostAsync<Dose>("doses", new Dose { MedicineId = made.Id, Time = Rest.Ago(1), ClientId = Rest.NewId() });
        await api.PostAsync<Dose>("doses", new Dose { MedicineId = made.Id, ClientId = id });
        var states = await browser.PageAsync("/feeding/medicines/states");
        Assert.Contains("Wait until", states);
        Assert.DoesNotContain("<input", states);
        var late = Browsing.Words(await browser.PageAsync($"/feeding/doses/late?id={id}&id={Guid.NewGuid()}"));
        Assert.Contains("is recorded, but check it. There's another dose at", late);
    }

    [Fact]
    public async Task Restoring_isnt_in_a_part_thats_redrawn()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var made = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Panadol", IntervalHours = 4 });
        Assert.Contains("data-fresh", await browser.PageAsync("/feeding/medicines"));
        await api.SendAsync<DeleteMedicineResponse>(HttpMethod.Delete, $"medicines/{made.Id}");
        var page = Browsing.Inside(await browser.PageAsync("/feeding/medicines?deleted=true"));
        Assert.Contains("Restore", page);
        Assert.DoesNotContain("data-fresh", page);
    }

    [Fact]
    public async Task Deleting_one_can_be_undone_then_and_later()
    {
        var (app, browser, api) = await OpenAsync();
        await using var _ = app;
        var made = await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Panadol", IntervalHours = 4, Active = true });
        async Task<string> DeleteAsync()
        {
            using var deleted = await browser.SubmitAsync(await browser.PageAsync($"/feeding/medicines/{made.Id}"), "delete");
            return await browser.PageAsync(deleted.Headers.Location!.ToString());
        }

        var after = await DeleteAsync();
        Assert.Contains("Medicine deleted", Browsing.Words(after));
        Assert.Empty(await AllAsync(api));
        using (await browser.SubmitAsync(after, "undo")) { }
        Assert.Single(await AllAsync(api));
        await DeleteAsync();
        using (await browser.SubmitAsync(await browser.PageAsync("/feeding/medicines?deleted=true"), "undo")) { }
        Assert.Single(await AllAsync(api));
        // Not beside another of its name: each would say when a dose may be given.
        await DeleteAsync();
        await api.PostAsync<Medicine>("medicines", new Medicine { Name = "Panadol", IntervalHours = 6, Active = true });
        using (var taken = await browser.SubmitAsync(await browser.PageAsync("/feeding/medicines?deleted=true"), "undo"))
            Assert.Contains("There's another called that now", Browsing.Words(await browser.PageAsync(taken.Headers.Location!.ToString())));
        Assert.Equal(6, Assert.Single(await AllAsync(api)).IntervalHours);
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync("/feeding/medicines/999", Ct)).StatusCode);
    }
}
