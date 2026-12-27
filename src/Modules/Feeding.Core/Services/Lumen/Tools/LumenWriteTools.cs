using System.Text.Json;
using Feeding.Services.Lumen.Proposals;

namespace Feeding.Services.Lumen.Tools;

/// <summary>
/// Staging tools (ADR-0008). Unlike the read tools these do NOT mutate data — they
/// resolve the request into a structured proposal that ChatService surfaces to the
/// caregiver as an approval card. The write happens only on confirmation, in
/// trusted app code. Advertised only when the matching create flag is on.
/// </summary>
public sealed class ProposeEventTool : ILumenTool
{
    private readonly LumenProposalService _proposals;
    public ProposeEventTool(LumenProposalService proposals) => _proposals = proposals;

    public string Name => "propose_event";
    public string Description =>
        "Propose logging generic event(s) (developmental firsts, injuries/illnesses, vaccinations/appointments, "
        + "or notes) for the caregiver to confirm. Does NOT save — the caregiver reviews and confirms each one. "
        + "Infer each category from intent; infer occurredAt from the message (default: now). For a SINGLE event use "
        + "the top-level title/category/occurredAt. When the caregiver gives a LIST of events (e.g. 'add these: 18th "
        + "May rocking on knees, 9th May said mum…'), pass them all in the `events` array instead — resolve each "
        + "date to an explicit local date (infer the most recent sensible year for bare dates like '14th Dec').";

    public string ParametersSchemaJson => """
        {"type":"object","properties":{
          "category":{"type":"string","enum":["Milestone","Health","Medical","Other"],"description":"Milestone=firsts/development; Health=injury/illness; Medical=vaccination/appointment; Other=anything else."},
          "title":{"type":"string","description":"Single event: short headline, e.g. 'First crawl', '6-month vaccines'."},
          "notes":{"type":"string","description":"Optional detail worth recalling."},
          "occurredAt":{"type":"string","description":"Local date or datetime (e.g. 2026-05-24 or 2026-05-24T08:00). Optional; default now."},
          "events":{"type":"array","description":"For logging MANY events at once — use this when the caregiver gives a list. Each item is one event.","items":{
            "type":"object","required":["title"],"properties":{
              "category":{"type":"string","enum":["Milestone","Health","Medical","Other"]},
              "title":{"type":"string","description":"Short headline for this event."},
              "notes":{"type":"string"},
              "occurredAt":{"type":"string","description":"Explicit local date/datetime for this event, e.g. 2026-05-18."}
            }}}
        }}
        """;

    public Task<string> ExecuteAsync(JsonElement args, CancellationToken ct) => _proposals.StageEventAsync(args);
}

public sealed class ProposeCatalogChangeTool : ILumenTool
{
    private readonly LumenProposalService _proposals;
    public ProposeCatalogChangeTool(LumenProposalService proposals) => _proposals = proposals;

    public string Name => "propose_catalog_change";
    public string Description =>
        "Propose adding to the food catalog — a meal made of ingredients — for the caregiver to confirm. Does NOT "
        + "save. List each ingredient by name (existing ones are reused, new ones created) and, for each, any "
        + "allergen/classification groups it belongs to (e.g. Egg, Gluten, Dairy) — only existing groups are kept. "
        + "Provide mealName to create a meal from the ingredients, or omit it to just add ingredients.";

    public string ParametersSchemaJson => """
        {"type":"object","required":["ingredients"],"properties":{
          "mealName":{"type":"string","description":"Name of the meal to create from the ingredients. Optional."},
          "mealNotes":{"type":"string","description":"Optional note about the meal."},
          "ingredients":{"type":"array","description":"The component ingredients.","items":{
            "type":"object","required":["name"],"properties":{
              "name":{"type":"string","description":"Ingredient name, e.g. 'Oats', 'Egg'."},
              "classifications":{"type":"array","items":{"type":"string"},"description":"Allergen/nutrient group names (existing groups only are kept)."}
            }}}
        }}
        """;

    public Task<string> ExecuteAsync(JsonElement args, CancellationToken ct) => _proposals.StageCatalogAsync(args);
}

public sealed class ProposeMealPlanTool : ILumenTool
{
    private readonly LumenProposalService _proposals;
    public ProposeMealPlanTool(LumenProposalService proposals) => _proposals = proposals;

    public string Name => "propose_meal_plan";
    public string Description =>
        "Propose creating/editing the 14-day meal plan for the caregiver to confirm. Does NOT save. Give entries as "
        + "{date (yyyy-MM-dd), meal (Breakfast/Lunch/Dinner/Snack), item}, where item is the name of an existing "
        + "MEAL, FOOD, or single INGREDIENT — including allergen ingredients like Peanut/Egg/Sesame (call get_catalog "
        + "+ get_food_introductions first). An item NOT in the catalog is allowed — it's clearly marked NEW and added "
        + "to the catalog when confirmed; for a new item give `tier` (Food/Ingredient) and its allergen `classifications`. "
        + "Mix meals with foods and allergen ingredients to keep up exposure. To EDIT an existing plan, call get_plan "
        + "first and change only the slots the caregiver wants: set replaceExisting to overwrite a slot, list slots in "
        + "clearSlots to empty them (remove), and leave the rest out. entries can be empty if you're only removing.";

    public string ParametersSchemaJson => """
        {"type":"object","properties":{
          "replaceExisting":{"type":"boolean","description":"Clear existing entries for the slots in entries before adding."},
          "clearSlots":{"type":"array","description":"Slots to empty (remove what's planned there).","items":{
            "type":"object","required":["date","meal"],"properties":{
              "date":{"type":"string","description":"Local date yyyy-MM-dd."},
              "meal":{"type":"string","enum":["Breakfast","Lunch","Dinner","Snack"]}}}},
          "entries":{"type":"array","description":"Slots to plan (up to ~14 days).","items":{
            "type":"object","required":["date","meal","item"],"properties":{
              "date":{"type":"string","description":"Local date yyyy-MM-dd."},
              "meal":{"type":"string","enum":["Breakfast","Lunch","Dinner","Snack"]},
              "item":{"type":"string","description":"Name of an existing meal/food/ingredient, OR a NEW one to add."},
              "tier":{"type":"string","enum":["Food","Ingredient"],"description":"For a NEW item only: what to create it as."},
              "classifications":{"type":"array","items":{"type":"string"},"description":"For a NEW item only: its allergen/nutrient groups (existing groups only are kept)."}
            }}}
        }}
        """;

    public Task<string> ExecuteAsync(JsonElement args, CancellationToken ct) => _proposals.StagePlanAsync(args);
}
