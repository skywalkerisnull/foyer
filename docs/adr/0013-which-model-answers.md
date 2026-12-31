# ADR-0013: Which model answers, and who receives what it's sent

28 December 2026. Built, and nothing is turned on. Amends [ADR-0011](0011-lumen-belongs-to-foyer.md).

## Context

Lumen asks one model, for every part, and only Lumen can. The household wants models to be a feature of the base system: any part may use one, all through LiteLLM, with a default for each
part, and some parts want more than one. Different models belong to different companies, so choosing a model is also choosing who receives the household's records.

## Decision

- **A part lists what it uses a model for** in `ModuleInfo`, as it does its settings. Every part with `ILumen` has its chat (`mise.chat`) without listing it.
- **Which model answers**: the use's own choice, else its part's, else the home's. The first one chosen is the only one tried. A conversation goes by the part it was begun in, and one begun at Home by the
  home's.
- **Whoever runs Foyer lists the models** (`Lumen:Models`): LiteLLM's alias, a title, and who receives what's sent (`SentTo`). One without a `SentTo` isn't offered. `Lumen:LiteLlm:DefaultModel` with
  `Lumen:SentTo` is still the home's default, and is in the list without being written there again. An adult chooses among them in Settings.
- **Agreeing is for a part and a recipient.** "Mise may send to DeepSeek" covers everything Mise uses models for, its chat in Lumen included. Each part is asked about by itself, so money and the baby's records are never covered by
  another part's yes. Every part starts with nobody. The server refuses a yes to somebody nothing would go to. If a use's model comes to belong to somebody its part may not send to, by its own choice, its part's, the home's, or an
  edited `SentTo`, that use stops until the part may. `SentTo` is compared as it's written, so rewording it asks again. A yes holds until it's taken back, and a part may have one for more than one company.
- **The question names everything the part uses models for**, and marks what runs by itself. The yes keeps what it named. If an update brings the part something new, the yes covers it and Settings says that it's new. If the new
  one runs by itself (`Background`), or one there was now does, it waits until an adult agrees again: nobody would be there to see it start.
- **A conversation is with one recipient.** Only parts that may send to that recipient are in it, each by its own yes: no tools, guide, search results or "Needs a look" from the others, and Lumen names them and says why.
  A part may send to more than one, so that conversations begun elsewhere can look in it.
- **What was said to one recipient isn't sent to another**, looked up or not. Each message keeps who it went to beside what was hidden (`Kept`), and an earlier one goes again only when both are the same.
- **Settings shows none of that order** (31 December 2026): nobody could tell what "the same as Mise's" meant beside "DeepSeek". "Lumen and AI" has a row for each app with its switch, and with one model there's nothing to pick. With
  several, each app has one picker of real models by name and company, for everything the app does, and "Home" has its own. Picking for Home keeps the apps that followed it on what they had, those that adult can see. A use with its own
  model, chosen earlier or through the API, is said in a line with a button that clears it. The order itself, the rows kept and the API are as they were.
- **When the home's model moves to another company**, Settings lists everything that stopped, with nothing ticked, and it stays off until its part may send there.
- **Settings says beside each part's chat which others can't be looked in from there, and why**, before anybody meets it in a conversation.
- **One switch over all of it.** "AI, for every app" (`home.lumen`, which was Lumen's own) stops every use of a model, so off means nothing leaves the house for one. Each part has its own besides.
- **A part's own permission for Lumen holds.** Where a part has one called `{part}.lumen`, Lumen looks in it only for people who have that.
- **An alias LiteLLM no longer has** is shown as gone, and what uses it gets no answer. Nothing else is tried. When LiteLLM can't be asked, Settings says that instead.
- **LiteLLM changes nobody's company either.** Every request says `disable_fallbacks`, the sample configuration has none, and `deploy/lumen.md` says to add none and never to give one alias to two companies. What
  an alias points to is LiteLLM's to say and Foyer can't see it: whoever changes that changes `SentTo` with it.
- **Any part's code can ask**, through `IModels`. The front alone has the gateway's key, so a part in its own container asks the front (`Self:FrontUrl`) at `/_models`, with a proof made from the keys the containers share: for just that
  question at just that address, once, within half a minute. Without one it's an address there isn't, signed in or not, and nothing of the question is read. Whether anyone is signed in is the asking container's word, as it
  is for everything a part does. Lumen goes by the same choice, agreement, hiding and gateway, and adds its tools and writing as it goes.
- **The asking part says what to hide, each time.** Without it nothing is sent. It's sent with the question, so it works with nobody signed in. Foyer hides the names and puts them back.
- **Whose it is to decide.** Any adult, except for a part that opens only to those let in: only an adult who's in chooses its models and agrees for it, and to any other its uses aren't mentioned. Anyone may take an agreement
  back, use the switch over all of it, or change the home's model, which stops a closed part's use rather than sending it to somebody else.
- **With nobody asking**, only a use that says `Background` is answered, and its switch says that it's sent by itself. An outside assistant's call never leads to a model, nor does one of Lumen's own tools or its search.
- **Limits**: length, size and silence as Lumen has them, a time for the whole answer, and a number a day for each use, which is a setting. Lumen's is still for each person. What was sent counts, answered or not: only
  a question that never reached the gateway is given back. Logs have the use, the model,
  how long and how it went, never what was said.
- **Adults only, in Settings or `ModelsService`.** No assistant's tool can call it.
- **Feeding's own Lumen is kept off for good: Foyer's answers there since [ADR-0022](0022-lumen-over-the-page.md)** ([ADR-0011](0011-lumen-belongs-to-foyer.md)). It has its own chat and its own way to the gateway, which know nothing of "AI models" or of who was agreed to. So
  it doesn't start, whatever was set or stored: its switches aren't in Settings, its API answers as it does when off, and its old conversations can still be read. `LumenSettings` in Feeding is the one place that says so, and
  only Feeding's own tests say otherwise.
- **Nothing a closed part has to set is shown to an adult who isn't in**, nor can they set it, whatever it's called. Nor are its features ([ADR-0012](0012-features.md)). Its permissions aren't on their own page either, only that there's a part to be let in to. Taking back an
  agreement for a part there isn't is answered like any other, so it tells nobody what there is.

## The interface

```csharp
// ModuleInfo(…, IReadOnlyList<ModelUse>? Models = null)

/// <param name="Id">The part's id and a name: "alpha.tidy". Choices are kept by it, so it never changes. "{part}.chat" is Lumen's.</param>
/// <param name="Background">Whether it may be asked with nobody there.</param>
/// <param name="ADay">How many times a day, until an adult says otherwise.</param>
public sealed record ModelUse(string Id, string Title, string Description, bool Background = false, int ADay = 20);

/// <summary>Asks a language model for one of a part's uses. It never throws for want of an answer: a part shows and does the rest.</summary>
public interface IModels
{
    /// <summary>Whether it would answer now, and who would receive it, for a page to say before anyone presses.</summary>
    Task<ModelState> StateAsync(string use, CancellationToken ct);

    Task<ModelAnswer<string>> AskAsync(string use, ModelQuestion question, CancellationToken ct);

    /// <summary>The schema is made from T and what comes back is read strictly as one. Anything else is no answer.</summary>
    Task<ModelAnswer<T>> AskAsync<T>(string use, ModelQuestion question, CancellationToken ct) where T : class;
}

/// <param name="Hiding">The names not to send. Null when they can't be had: nothing is sent. None to hide is an empty list.</param>
/// <param name="Longest">In tokens. A model that thinks first uses it for that too.</param>
public sealed record ModelQuestion(string Instructions, string Text, Hidden? Hiding, int Longest = 2000);

public sealed record ModelState(string? SentTo, NoAnswer? Why); // Ready when there's no Why
public sealed record ModelAnswer<T>(T? Value, string? SentTo, NoAnswer? Why) where T : class;

public enum NoAnswer { Off, NotAgreed, NoModel, NothingHidden, NobodyAsking, NotForAssistants, EnoughToday, TooLong, NotAnswering, Unreadable }
```

```
Lumen__Models__0__Alias=claude
Lumen__Models__0__Title=Claude
Lumen__Models__0__SentTo=Anthropic, in the United States
```

## What follows

- Choices and agreements are rows of `home.settings`, read by the front, and need no migration. Each use's day is counted in one small table, `home.model_use`, as `home.lumen_use` is by person. With the database away nothing can be counted, so nothing is sent.
- Lumen's switches that are on now ask once more, because who was agreed to was never written down.
- Whether a provider holds to a schema is up to it, so Foyer checks each answer itself: a name that isn't in the schema, one missing, one twice, a value that isn't among an enum's, or anything written around it is no answer.
- What comes back is cleaned as Lumen's answers are, and names are put back in the words once the JSON has been read. A null in a list that can't hold one, and a number too big to be one, are no answer either.
- A part asks for a record of its own. Text, something that could be anything, and generic types whose nulls can't be checked (a `List<string>` by itself, a `Box<string>`) throw `ArgumentException`: that's a mistake in the code, and it's
  said whether or not there's a model. The schema goes as it is, with no names taken out: it's our own code.
- JSON that fits is still what a stranger wrote, who may have been misled by something in the text. A part checks its values as it would what a person typed, shows them as text, and changes nothing by them without a person. `IModels` says so.
- A name only another part knows isn't hidden in what one part sends by itself, just as Lumen hides only for the parts it may look in.
- Specialists (their own name, tools and cards) aren't decided here. A use is where one would hang: it already has an id, a title, a model and an agreement.

## Decided since

**Agreeing was once for each use, and is now for each part and company.** Since 28 December 2026, one yes a part is enough to read and answer properly, and the parts stay apart. Nothing had been agreed to by then, so nothing is
carried over.

**A use may send pictures.** 30 December 2026, for cooking ([Mise's ADR-0012](../mise/adr/0012-asking-lumen-while-cooking.md)). It says so when it's declared, its question carries JPEGs, and they go as `image_url` parts. The front
asks the gateway whether the chosen model can look (`supports_vision`). One that can't isn't sent a picture, and one that refuses it is said to have; words go on as before. `IModels.PreviewAsync` gives the request as it would go, for a person to read first.

## Built as proposed, unless something here says otherwise

Each is easy to change.

1. **Does turning Lumen off stop every use of a model, or only the chat?** Proposed: every use, with the switch renamed "AI models". One switch then means nothing leaves the house for a model, and each part has
   its own switch still.
2. **When the home's default moves to another company, are the parts that follow it agreed again one at a time?** Proposed: one page lists them all, nothing ticked, and each part stays off until it's ticked. The other
   way is one button for all, which is quicker and easier to press without reading.
3. **When a conversation's model changes company, is all of what was said before left behind?** Proposed: yes, small talk too, and Lumen says so. It then remembers nothing from before the change. The other way sends on
   the messages for which nothing was looked up, though a person may have typed something private in one.
