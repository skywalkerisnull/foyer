// Lists which ingredient lines would read differently if they were read again now. It opens no database and changes nothing: lines come in on stdin,
// what would change goes to stdout.
//
//   printf '500 g flour (4 cups)\n' | dotnet run --project tools/Mise.ReadAgain
//
// With what's stored, so that lines read by an older Mise are told against that (reading a database is all this does to it):
//
//   psql -d foyer -c "COPY (SELECT r.title, i.original_text, i.quantity, i.unit, i.name, i.note FROM mise.recipe_ingredients i
//     JOIN mise.recipes r ON r.id = i.recipe_id ORDER BY r.title, i.position) TO STDOUT" | dotnet run --project tools/Mise.ReadAgain
using Mise.Server.Recipes;

try
{
    var (changes, lines) = ReadAgain.Look(StandardInput());
    foreach (var recipe in changes.GroupBy(c => c.Recipe))
    {
        if (recipe.Key.Length > 0) Console.WriteLine(recipe.Key);
        foreach (var change in recipe) Console.WriteLine($"  {change.Line}\n    was  {change.Was}\n    now  {change.Now}");
    }

    Console.WriteLine($"{changes.Count} of {lines} lines would read differently.");
    return 0;
}
catch (FormatException wrong)
{
    Console.Error.WriteLine(wrong.Message);
    return 1;
}

static IEnumerable<string> StandardInput()
{
    while (Console.In.ReadLine() is { } line) yield return line;
}
