# Connecting an AI assistant

An assistant such as Claude can use Foyer at `https://foyer.home.example/mcp`, as one person and only for what that person allows
([ADR-0006](adr/0006-what-an-assistant-may-do.md)). None can connect until whoever runs Foyer does steps 1 to 3. The steps are for Microsoft Entra ID.

> **Try it with one assistant first.** Foyer knows people by the subject in their token. Entra ID makes that different for different applications, and its documentation
> doesn't say whether an assistant's token for Foyer carries the one Foyer knows the person by. If it doesn't, Foyer treats the assistant as a stranger's: it gets nothing, and nothing is harmed.
> This hasn't been seen working with a real Entra ID yet.

The addresses in step 2 were looked up on 30 December 2026. Check them in the assistant's own documentation.

## 1. A scope just for assistants

In the Entra admin centre, open **App registrations**, Foyer's registration, then **Expose an API**, then **Add a scope**:

- Name: `assistant`. Its full name is then `api://<Foyer's client id>/assistant`.
- Who can consent: **Admins and users**.
- Say in the consent text that an AI assistant can use Foyer for the person, as far as they allow it there.

## 2. A registration for the assistant

Make a new registration for each assistant, for accounts in your own directory only. Its redirect address depends on the assistant:

| Assistant | Platform | Redirect address | Secret |
| --- | --- | --- | --- |
| Claude Code, on your own computer | Mobile and desktop applications | `http://localhost/callback` | None |
| Claude on the web, desktop and phone | Web | `https://claude.ai/api/mcp/auth_callback` | Try with one: Claude's documentation, as far as it could be read, doesn't say |

Under **API permissions**, choose **Add a permission**, find Foyer's registration, and add `assistant` only. **Never add Foyer's ordinary scope**, which is for people's own browsers.

Claude Code connects from your computer, so it is the simplest to try. Claude on the web connects from Anthropic's servers, so Foyer has to be reachable from the internet.

## 3. Tell Foyer about it

In `.env`, beside `docker-compose.yml`:

```
FOYER_ASSISTANT_SCOPE=api://11111111-1111-1111-1111-111111111111/assistant
```

In `assistants.env`, a line for each assistant, with its client id and the name people see:

```
Auth__Assistants__22222222-2222-2222-2222-222222222222=Claude Code
```

Then create the container again. A client id isn't secret. A client secret is: it goes into the assistant itself, never into Foyer, these files or a chat.

## 4. Connect

For Claude Code:

```
claude mcp add --transport http --client-id 22222222-2222-2222-2222-222222222222 --callback-port 8765 foyer https://foyer.home.example/mcp
```

Then type `/mcp` in Claude Code, choose `foyer`, and sign in as yourself. Entra ID doesn't look at the port of a `localhost` address, so any free one does.

For Claude on the web, add a custom connector with Foyer's `/mcp` address, and give it the client id and the secret.

## 5. Allow it

It starts with nothing. Ask it what it can do in Foyer: it says so, and gives you a link when it needs more. You can also open `/assistants` in Foyer.

- Choose for each part whether it may look, or look and change. You can take it back there at any time.
- **Prospera asks once more**, at `/prospera/profile/assistant`. Each person decides for themselves. Your assistant sees what is yours and what is joint; what is only somebody else's stays
  hidden until they agree too. Agreeing also lets the assistants of others who have agreed see what is yours.
- Some things wait for your yes every time, such as a new rule in Prospera.

## If it doesn't work

- **It signs in, but Foyer doesn't know who it is.** This is the subject described at the top. Take the assistant out of `assistants.env`, and say so in an issue, without any token in it.
- **Entra ID says the redirect address doesn't match.** Compare it with step 2, and check that it's under the right platform.
- **Entra ID asks for a client secret from Claude Code.** The address is under **Web**. Move it to **Mobile and desktop applications**.
