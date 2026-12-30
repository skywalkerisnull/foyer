# ADR-0012: Features, for the household and for each child

28 December 2026. Built, and used by no part yet: Feeding is first.

Amended by [ADR-0019](0019-settings-cascade.md), accepted 28 December 2026 and built as far as this: a feature is a narrowing setting for the household and a subject, kept, read, listed and changed with the rest. `FeaturesService` is another way to the same. `IFeatures` and `[NeedsFeature]` stay as they are.

## Context

A household doesn't use all of a part. One that never expresses has no use for a pump's page, and solids mean nothing for a newborn while they're half of what's logged for an older child. Settings
(ADR-0008) could turn something off for everybody, but nothing hid its tab, refused its pages or silenced its reminders, and nothing could say it of one child.

## Decision

- **A part lists its features** in `ModuleInfo.Switches` (`Features` was taken, by what a part publishes): an id (`feeding.solids`), a title, a description, whether it's on until somebody chooses, and
  whether it can be chosen for each of what the part looks after.
- **The household's answer is a setting**, a flag read at `Features:{id}`, so keeping it, what the container was given and the few seconds it takes to be in use everywhere are ADR-0008's. *(It wasn't listed
  among the settings at first, and had a place on the page of its own. Since step 6 of ADR-0019 it's with its part's other settings, under "What's used".)* A container given anything but true or false there doesn't start: taken for what's usual, a mistyped "off" would be on.
- **For one subject there's a row** in `home.setting_values` (ADR-0019), and in `home.feature_choices` too until going back a version no longer matters. **A subject can only narrow**: it's on for one when it's on for the household and wasn't turned off
  for that one. Unsaid, it follows the household.
- **Whom a feature is for is the part's to say** (`IFeatureSubjects`), asked over the part's own signed-in route as search is, by the settings page alone and as the adult looking at it. With the part down, or
  closed to them, the page has the household's switches and refuses a change for a subject in the same words whether or not there is one. Nobody the part is closed to is told a name.
- **The shell obeys it.** `Tab.Feature` hides a tab. `[NeedsFeature]` on a page or an address answers 404 and on the API FAILED_PRECONDITION with the feature's title, always after signed out, closed and not
  permitted, so an off feature tells a stranger nothing. A `NotificationKind` or a `DatedItem` with a `Feature` is silent with it. A part's first tab can't have one: it's where the switcher goes.
  A `Setting` with a `Feature` isn't listed or changed while it's off, and comes back as it was (ADR-0019, step 6).
- **One subject's answer is for the part to check**, with `IFeatures.On(feature, subject)`, in its pages, API, reminders, dates, search and "Needs a look": only the part knows whom each is about.
- **An id nobody lists is a mistake, never on or off.** `IFeatures` throws. On a tab, a kind of notification, a page or an address it stops the container starting.
- **Off deletes nothing.** On again, all of it is there. Where being off could matter, the feature's description says what won't be seen: medicines, that a dose is due.
- **What was logged with no connection isn't lost.** One sent from a phone's queue after its feature was turned off is refused with `error=` and `keep=` in the address, and stays in the queue saying why, until
  it's on again or whoever logged it removes it, asked first because it's lost. A part refuses the same way for a subject, or when it can't tell whose the record is.
- **Two exceptions, for what has happened already.** One is a spray. Potager records one from a phone's queue though spraying is off, whether it was made before that or on a phone that hadn't heard. Somebody did spray, and a refusal would hide "No picking
  until" from everyone else. The same goes for one that was refused for something else and is put right from its own form, and for one whose form was open when spraying was turned off: the form was given to them.
  Only a new one is refused, by the page or the API. Removing a spray, and putting its days right, are taken either way.
  The other is seed kept from a harvest or a planting that's finished: sent from a phone's queue, all of it is recorded, the packet too, and the answer says the packet shows when the seed bank is on. A refusal
  would hold back the harvest as well, and leaving the seed out would lose it. A planting sent the same way keeps the packet it was sown from.
  For the same reason as the spray, being off hides none of the garden's warnings about picking.
- **What was saved before it was turned off is never called unsent.** Sent again because the answer was lost, it's answered as done, as it is while the feature's on: otherwise it would be written down twice, and a
  medicine twice is two doses. That's only for whoever sent it (`home.sent_changes.sent_by`): to anyone else it's a change like any other, refused.
- **Adults only**, on the settings page or `FeaturesService`, and no assistant's tool, as settings are. A part that opens only to those let in keeps its features to the adults who are in: to any other they aren't
  listed, and changing one is answered as if there were none.
- **When a subject goes for good** the part says so (`IFeatureChoices.ForgetAsync`), and what was chosen goes too. Its id is never given to another.

## What this isn't

Whether a person may see or do something is ADR-0007's permissions, person by person, from their sign-in. A feature is what the household uses, the same for everyone in it. Turning one off is no way to keep
something from someone, and a permission is no way to hide what nobody uses.

## Consequences

- Settings that are flags today stay as they are.
- A part with no features is as it was: nothing is asked of it and the page has nothing for it.
- A form open when its feature is turned off, sent from a page that's connected, gets the page for something that isn't there.
- A feature a part hasn't started with this version for isn't shown yet, as with settings.
- With the database gone, the last known answers hold.
