# Lumen on the server

Lumen (`docs/adr/0011`) and anything else in Foyer that uses a language model (`docs/adr/0013`) ask it through a LiteLLM gateway. It can be one that's already on the home network, or the `feeding-lumen` service in `docker-compose.yml`, for a home without one. Without the lines below there's none of it and nothing in Foyer mentions it. Values are typed on the server, beside `docker-compose.yml`, and never go in the repository.

## On a page

Whoever runs Foyer can give all of this under **Running Foyer**, **AI gateway**: the address (`http://feeding-lumen:4000` for the bundled one), a key, and each model's name at the gateway and who receives what's sent to it. It's in use at once. **Try it** asks the gateway for its list of models and sends nothing else.

Giving it sends nothing: a model has to be chosen in Settings and each app agreed to. Changing the address asks for every app to be agreed to again; changing who a model sends to means choosing it and agreeing again.

The lines below still work instead, and win. **Keep these here instead** copies them across.

## With the gateway on the home network

Only `lumen.env` is needed, below, with these two lines its own. Leave `lumen` out of `COMPOSE_PROFILES`, so the bundled one doesn't run, and give the provider's key to the gateway and not to Foyer.

| Line | What it is |
| --- | --- |
| `Lumen__LiteLlm__BaseUrl=http://<the gateway's address>:4000` | Reachable from the `foyer` container |
| `Lumen__LiteLlm__ApiKey=sk-…` | A key made on that gateway for Foyer alone, which may use only the models named here |

What goes to it crosses the home network. Use `https` if the gateway has it. "Who receives it", below, is that gateway's to keep too.

## With the bundled one

In `.env`:

| Line | What it is |
| --- | --- |
| `COMPOSE_PROFILES=lumen` | Starts the gateway. With the camera: `camera,lumen` |
| `FEEDING_LITELLM_KEY=sk-<openssl rand -hex 24>` | The gateway's own key |
| `DEEPSEEK_API_KEY=…` | The provider's. Only the gateway is given it |

In `lumen.env` (`chmod 600`):

| Line | What it is |
| --- | --- |
| `Lumen__LiteLlm__BaseUrl=http://feeding-lumen:4000` | The gateway |
| `Lumen__LiteLlm__ApiKey=sk-…` | The same key as in `.env` |
| `Lumen__LiteLlm__DefaultModel=deepseek` | A model's name in `deploy/feeding/litellm.yaml`. It must be able to call tools |
| `Lumen__SentTo=DeepSeek, in China` | Who receives what's asked and looked up, as Settings and Lumen's own page say it. **That model isn't offered without it.** Change it whenever what the name points to changes |

For more to choose from in Settings, three lines each, counting from 0:

| Line | What it is |
| --- | --- |
| `Lumen__Models__0__Alias=claude` | Its name in `deploy/feeding/litellm.yaml` |
| `Lumen__Models__0__Title=Claude` | What Settings calls it. Without one it goes by the company, the first words of `SentTo` |
| `Lumen__Models__0__SentTo=Anthropic, in the United States` | Who receives what's sent to it. Without it, it isn't offered |

If `feeding.env` already has the first three, only `Lumen__SentTo` is needed. Feeding's own Lumen, which they were for, is part of this one now, and is off until an adult turns it on for Feeding.

Then `docker compose up -d`. The gateway needs over 1 GB of memory. An adult then says, for each part, who it may send to: the first time they press **Ask Lumen** there, or in Settings, under **Lumen and AI** or on the app's own page. Everything starts off. The limits are there too.

To try it without a provider, use `lumen-mock` as the model (the bundled gateway's): it always says the same thing, and nothing leaves the server.

## Photos

Mise can send a photo of what's cooking (`docs/mise/adr/0012`). It needs a model that can look at pictures. LiteLLM knows that of the usual ones; for any other, say so beside it in the gateway's own list:

```yaml
    model_info:
      supports_vision: true   # or false
```

With `false`, cook mode asks for words alone. With nothing said, Foyer tries, and says so if the model refuses. Let the gateway take requests of 6 MB, and its log keep none of them: turn off `store_prompts_in_spend_logs` and any callback that keeps messages, or photos and questions stay there after Foyer has removed its own.

## Who receives it

An adult agrees that a part may send to a recipient, by the words in `SentTo`, and Foyer can't see past the gateway. So:

- **Set no fallbacks in LiteLLM** (`fallbacks`, `default_fallbacks`, `context_window_fallbacks`, `content_policy_fallbacks`). Foyer asks for none each time (`disable_fallbacks`), but one there would be one mistake from another company.
- **Never give one name to two companies.** LiteLLM shares requests out among entries with the same `model_name`.
- **If a name comes to point to another company, change its `SentTo` at the same time.** Better, give the new one a name of its own.
- Changing `SentTo`, even its wording, stops what uses that model until an adult agrees again.

## Changing it

To another model or company: add it to `litellm.yaml` and to the lines above, then choose it for each app in Settings, under **Lumen and AI**. What it would be used for stays off until its part may send to whoever receives it.

A name said to be two companies', in `Lumen__Models` or there and in `Lumen__SentTo`, isn't offered at all, and the front's log says so as it starts. If the default model is also in the list, change both lines.

**Before a part relies on answers in JSON** (`IModels.AskAsync<T>`), try it on the real gateway with the model chosen for it. Foyer asks for them with `response_format: json_schema`. A gateway or model may refuse that, and `drop_params` in `litellm.yaml` may leave it out without a word. The answer is checked just as strictly either way, so what's wrong is no answer, never a wrong one: but it could be no answer every time.

In separate containers, only the front needs any of this. A part that asks a model itself needs `Self__FrontUrl`, the front's address inside, and the same Data Protection keys as the front.

To stop it at once: turn off **AI, for every app** under Foyer in Settings. To remove it, delete `lumen.env` and `docker compose up -d`. Conversations stay in `home.lumen_conversations`.
