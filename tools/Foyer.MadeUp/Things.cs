using System.Text;

namespace Foyer.MadeUp;

/// <summary>What's in the house, with its papers, what it needs doing and who does it.</summary>
internal static class Things
{
    public static async Task FillAsync(Household home, When when)
    {
        const string Api = "tablinum/v1/";
        var people = (await home.GetAsync("Alex", Api + "people"))["people"]!.AsArray();
        string Person(string name) => (string?)people.FirstOrDefault(p => (string)p!["name"]! == name)?["id"] ?? "";

        var things = new Dictionary<string, string>();
        foreach (var (name, place, kind, make, model, serial, bought, from, warranty, notes) in new (string, string, string, string, string, string, int, string, int, string)[]
        {
            ("Dishwasher", "Kitchen", "APPLIANCE", "Kelso", "DW-600", "K6-104-22871", -690, "Marlow Appliances", 40, "The bottom arm lifts straight off. Salt goes in every second month."), ("Heat pump hot water", "Side of the house", "APPLIANCE", "Ambient", "HP270", "A27-0091", -400, "Tap Doctor Plumbing", 1425, ""),
            ("Fridge", "Kitchen", "APPLIANCE", "Kelso", "FR-520", "K5-880-10233", -1200, "Marlow Appliances", -105, ""), ("Smoke alarms", "Hall and bedrooms", "BUILDING", "Sentry", "Six of them, linked", "", -900, "", 2750, "Sealed for ten years, tested by hand."),
            ("Gutters", "Outside", "BUILDING", "", "", "", 0, "", 0, "The back corner by the lemon tree fills first."), ("Mower", "Shed", "TOOL", "Bandicoot", "B40", "B40-5512", -510, "Ferndale Hardware", 220, "Two batteries, one charger."),
            ("Air conditioner", "Living room", "APPLIANCE", "Northerly", "NX-71", "NX7-33120", -1500, "Bright Spark Electrical", 325, ""), ("Sam's bike", "Shed", "VEHICLE", "Larrikin", "Commuter 3", "LC3-9021", -260, "Second Gear Bikes", 470, ""),
        })
        {
            var made = await home.PostAsync("Alex", Api + "things", new
            {
                name, place, kind = "THING_KIND_" + kind, make, model, serial, notes, boughtOn = bought == 0 ? "" : when.Day(bought), boughtFrom = from, warrantyUntil = warranty == 0 ? "" : when.Day(warranty),
            });
            things[name] = (string)made["id"]!;
        }

        foreach (var (thing, kind, name, lines) in new (string, string, string, string[])[]
        {
            ("Dishwasher", "MANUAL", "Kelso DW-600 user manual.pdf", ["Kelso DW-600", "User manual", "Cleaning the filter: page 14"]), ("Dishwasher", "RECEIPT", "Marlow Appliances receipt.pdf", ["Marlow Appliances", "Dishwasher DW-600", "Paid in full"]), ("Dishwasher", "WARRANTY", "Two-year warranty.pdf", ["Kelso", "Two years, parts and labour"]),
            ("Heat pump hot water", "MANUAL", "HP270 owner's guide.pdf", ["Ambient HP270", "Owner's guide"]), ("Air conditioner", "MANUAL", "NX-71 manual.pdf", ["Northerly NX-71", "Manual"]), ("Mower", "RECEIPT", "Ferndale Hardware receipt.pdf", ["Ferndale Hardware", "Mower B40"]), ("Fridge", "MANUAL", "FR-520 quick guide.pdf", ["Kelso FR-520"]),
        })
        {
            await home.PostAsync("Alex", $"{Api}things/{things[thing]}/papers", new { kind = "PAPER_KIND_" + kind, name, content = Convert.ToBase64String(Pdf(lines)) });
        }

        var trades = new Dictionary<string, string>();
        foreach (var (name, does, phone) in new[] { ("Bright Spark Electrical", "Electrician and air conditioning", "0491 570 006"), ("Tap Doctor Plumbing", "Plumber", "0491 570 156"), ("High and Dry", "Gutters and roofs", "0491 570 157") })
        {
            trades[name] = (string)(await home.PostAsync("Alex", Api + "trades", new { name, does, phone }))["id"]!;
        }

        var supplies = new Dictionary<string, string>();
        foreach (var (name, size, left) in new[] { ("Air conditioner filter", "NX-71", 1), ("Dishwasher salt", "2 kg", 2), ("Fridge water filter", "FR-5", 0), ("Batteries", "AA", 11), ("Mower blade", "40 cm", 1) })
        {
            supplies[name] = (string)(await home.PostAsync("Sam", Api + "consumables", new { name, size, left }))["id"]!;
        }

        foreach (var j in new (string Thing, string Name, object When, string Person, int Due, int Minutes, string[] Steps, string? Uses, int Page)[]
        {
            ("Dishwasher", "Clean the filter", Months(1), "Robin", 0, 10, ["Take out the bottom rack.", "Turn the filter to the left and lift it out.", "Rinse it under the tap and brush the mesh.", "Put it back and turn it until it clicks."], null, 14),
            ("Air conditioner", "Change the filter", Months(6), "Sam", 3, 20, ["Turn it off at the wall.", "Lift the front panel.", "Swap the filter, arrow pointing in."], "Air conditioner filter", 22), ("Smoke alarms", "Test every alarm", Months(1), "Alex", 9, 10, ["Warn everyone first.", "Hold the button until all six sound."], null, 0),
            ("Gutters", "Clear the gutters", Months(6), "", -4, 90, ["Start at the back corner.", "Bag the leaves for the compost."], null, 0), ("Heat pump hot water", "Service", Months(12), "", 34, 0, [], null, 8), ("Fridge", "Change the water filter", Months(6), "Alex", 16, 5, [], "Fridge water filter", 0),
            ("Mower", "Sharpen or change the blade", Months(12), "Sam", 47, 30, ["Take the battery out.", "Undo the centre bolt."], "Mower blade", 0), ("Dishwasher", "Top up the salt", Months(2), "Ella", 21, 5, [], "Dishwasher salt", 9),
        })
        {
            await home.PostAsync("Alex", Api + "jobs", new
            {
                thingId = things[j.Thing], name = j.Name, schedule = j.When, personId = j.Person.Length > 0 ? Person(j.Person) : "", nextDue = when.Day(j.Due), minutes = j.Minutes, steps = j.Steps, manualPage = j.Page,
                uses = j.Uses is null ? Array.Empty<object>() : [new { consumableId = supplies[j.Uses], amount = 1 }],
            });
        }

        foreach (var (thing, what, days, trade, cents, note) in new[]
        {
            ("Air conditioner", "Serviced and topped up", -170, "Bright Spark Electrical", 21900, "Said the outdoor unit wants more air round it."), ("Dishwasher", "New door seal", -88, "Bright Spark Electrical", 14500, "Under warranty next time: ring Kelso first."), ("Gutters", "Cleared, and one bracket replaced", -190, "High and Dry", 28000, ""),
            ("Heat pump hot water", "Put in", -400, "Tap Doctor Plumbing", 389000, ""),
        })
        {
            await home.PostAsync("Alex", Api + "work", new { thingId = things[thing], what, doneOn = when.Day(days), tradeId = trades[trade], costCents = cents, note });
        }
    }

    private static object Months(int count) => new { every = new { count, unit = "UNIT_MONTHS" } };

    /// <summary>A page of a PDF with a few lines on it.</summary>
    internal static byte[] Pdf(params string[] lines)
    {
        var text = "BT /F1 24 Tf 72 760 Td 34 TL " + string.Concat(lines.Select(l => $"({l.Replace("(", "\\(", StringComparison.Ordinal).Replace(")", "\\)", StringComparison.Ordinal)}) Tj T* ")) + "ET";
        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>", "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
            $"<< /Length {text.Length} >>\nstream\n{text}\nendstream", "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        ];
        var (pdf, at) = (new StringBuilder("%PDF-1.4\n"), new List<int>());
        foreach (var (o, i) in objects.Select((o, i) => (o, i)))
        {
            at.Add(pdf.Length);
            pdf.Append(System.Globalization.CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n{o}\nendobj\n");
        }

        var table = pdf.Length;
        pdf.Append(System.Globalization.CultureInfo.InvariantCulture, $"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var start in at) pdf.Append(System.Globalization.CultureInfo.InvariantCulture, $"{start:0000000000} 00000 n \n");
        pdf.Append(System.Globalization.CultureInfo.InvariantCulture, $"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{table}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(pdf.ToString());
    }
}
