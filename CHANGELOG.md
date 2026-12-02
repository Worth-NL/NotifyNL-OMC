## 2.4.2

- Every response to Open Notificaties gets its own details (message, cases and reasons), also when het OMC answers several notifications at the same time (#274)
- The live trace-log on `/status/flow` names every step by its card (#275), so by its API: KlantAPI, ZaakAPI, ObjectenAPI, ProductenAPI and so on instead of `openklant`, `openzaak`, `objecten` and `openproduct`. A Berichtenbox send Notify NL does not accept now says that NotificatieAPI delivers it again
- Names `Test` instead of `Staging` as the example `ASPNETCORE_ENVIRONMENT` for a test environment that uses `BRP_GEBRUIK_TESTADRES` (#276), in the error message het OMC refuses to start with, the code remarks and the docs: the `notifynl-omc-nodep` Helm chart only allows `Development`, `Test` and `Production`. Wording only; any value other than `Production` already worked
- **The klantcontact texts are fixed in het OMC** (#270). The `VARIABLES_UXMESSAGES_*` settings are no longer read: leftover ones are ignored and can be removed, and the four letter ones no longer have to be set. Every channel gets a fixed Dutch subject and body for a delivered and a failed notification, also the Berichtenbox, which got an empty one until now. A failed letter now gets the letter subject as its onderwerp instead of the body text, and the letter klantcontact gets a body. A delivered SMS, for which Notify NL returns no subject, now gets the fixed one too. Texts an installation had set itself are no longer used
- **A Berichtenbox attachment that cannot be fetched now fails the notification** (#271), so Open Notificaties delivers it again, instead of the bericht going out for good without it. This covers the Documenten API being unreachable, a 5xx, a 408, a 429 and a timeout
- **A bericht never goes out without its attachments, in the Berichtenbox or as a letter** (#271). When an attachment cannot be used and trying again will not change that (any other 4xx, such as 404 or 403, a download link that is not a URL, a document without content, or for the Berichtenbox without a file name, or an attachment whose URN names no document), or when the letter follows a failed delivery (nothing delivers that again), nothing is sent: a failed klantcontact names the attachment and the reason, and has `verdereActieOndernomen` false, so an employee can pick it up manually. Until now the Berichtenbox skipped such an attachment, and both channels silently left out one without a usable URN or content. A bericht without attachments goes out as before
- **Every image contains the status dashboard; `DASHBOARD_ENABLED` alone switches it on** (#272). The `BUILD_DASHBOARD` build argument is gone. Release images were built without it, so `DASHBOARD_ENABLED=true` on a release image silently redirected `/status` and `/status/flow` to `/swagger`. Without `DASHBOARD_ENABLED=true` nothing changes: the dashboard is not served and its paths answer `404`
- **Open Notificaties gets 201 when het OMC sent something** (#277), like `/Notify/Confirm` answers 201 when it created a klantcontact: a notification handed to Notify NL (e-mail, SMS, letter, Berichtenbox, printstraat), a KTO handed to the KTO provider, or a Decision Made message object created. 202 now means het OMC processed the event but sent nothing new: it had been sent before, a Berichtenbox bericht needed no action, or a failed klantcontact was registered instead. Until now both were 202. 206 for a notification het OMC does not act on is unchanged. Open Notificaties counts every 2xx as delivered, so nothing is delivered again because of this; only monitoring that looks for 202 on a send needs to look for 201
- **The klantcontact of a Berichtenbox bericht shows the bericht itself** (#280). Notify NL does not keep the content of Berichtenbox messages, so every such klantcontact got its placeholder ("NotifyNL heeft geen inzicht in de inhoud van berichtenboxberichten") as its body. Het OMC now fetches the bericht from Open VTB again and uses its `onderwerp` and `berichtTekst`. When Open VTB cannot be reached, the klantcontact gets the fixed Berichtenbox texts and is still registered
- **A Berichtenbox letter can go without an oplegbrief** (#273), with the new setting `BERICHTENBOX_BRIEF_ZONDER_OPLEGBRIEF` (default off, so nothing changes unless it is switched on). When on, the letter for a bericht with attachments is the attachment itself: het OMC sends the PDF to Notify NL's precompiled endpoint instead of the `NOTIFY_TEMPLATEID_LETTER_MESSAGEBOX` template, and Notify NL merges two attachments into one letter. A bericht without attachments gets no letter at all: het OMC registers a failed klantcontact saying why, with `verdereActieOndernomen` false, for manual follow-up. BRP is then not called: Notify NL reads the address from the address window of the first attachment, so het OMC cannot guarantee the letter reaches the right address. Het OMC logs a warning at startup when it is on

## 2.4.1

- Every notification gets its own personalisation and its own query state, also when het OMC processes several notifications at the same time
- **Decision Made creates its message object only once per notification.** The object gets a UUID based on the `besluitinformatieobject` the notification is about, so a redelivery from Open Notificaties (for example when het OMC answers after its time-out) no longer creates, and e-mails, a second message. When Open Objecten refuses the create, het OMC looks the object up and treats the notification as processed when it exists. Every document linked to a besluit still gets its own message. When Open Objecten does not keep the UUID het OMC sends, het OMC logs a warning: a redelivery then still creates a second message

## 2.4.0

- The `/status/flow` dashboard names every register by its API instead of its product: NotificatieAPI, ZaakAPI, KlantAPI, ObjectenAPI, ObjecttypenAPI, BesluitenAPI, ProductenAPI, BerichtenAPI and CatalogiAPI, also in the check details. OpenZaak, OpenKlant, Open Notificaties, Open VTB and Open Product are no longer mentioned there
- **Open VTB is optional**, like Open Product: every Open VTB setting may stay empty, and an empty `ZGW_ENDPOINT_OPENVTB` switches the Berichtenbox flow off. The status page shows it as disabled and a Berichten CloudEvent that arrives anyway is aborted with `206`. Until now het OMC failed every ZGW call without `ZGW_AUTH_KEY_OPENVTB`, even when the flow was not used
- **Never sends the same notification twice**, in every scenario (#247). Before every send - e-mail, SMS and letter in the zaak, besluit and taak scenarios, the product e-mail per eigenaar, the printstraat letter, and MOBB, e-mail and letter in the Berichtenbox flow - het OMC asks Notify NL whether a notification of that kind with exactly this reference already exists, and if so sends nothing. A notification that Open Notificaties delivers again after a failure, or a retried delivery-receipt callback, therefore no longer reaches the citizen a second time. If the lookup itself fails, het OMC does not send blindly but fails, so it is retried. For this the reference no longer holds a time, and the dashboard's trace identifier inside it is derived from the notification instead of being random; the dashboard reads the hand-off time from the receipt's `created_at` instead
- **Writes a klantcontact only once per delivery receipt.** Every klantcontact from a delivery receipt now carries the Notify NL notification id in its `metadata` (`notifyNotificationId`). Before writing, het OMC looks for a klantcontact of that partij, onderwerpobject and kanaal with that id; when a retried or duplicate receipt finds one, it only completes what was missing (linking het OMC's actor, and for the printstraat attaching the PDF) instead of writing a second klantcontact. A failed link still answers the receipt with an error, so Notify NL retries it - safely now. Two receipts within the same milliseconds can still both write one (Worth-NL/notifynl-api#71)
- **Berichtenbox: a send Notify NL does not accept is retried instead of falling back** (#243). Notify NL's direct answer only says whether it took the send; whether the Bericht reaches the Berichtenbox comes minutes later, from the delivery receipt. When Notify NL does not accept the MOBB send, or the e-mail sent because the Bericht is not for the Berichtenbox, het OMC now fails so Open Notificaties delivers the CloudEvent again, like every other scenario, instead of going on to e-mail or letter. A technical hiccup no longer costs the citizen a paper letter. When the e-mail comes from a delivery receipt (MOBB failed), nothing delivers it again, so a refused e-mail still goes on to the letter, without saying in it that an e-mail failed
- **Berichtenbox: no e-mail template means no e-mail step** (#263). When `NOTIFY_TEMPLATEID_EMAIL_MESSAGEBOX` is not set, het OMC skips the e-mail step and goes straight to the letter, without a (failed) klantcontact for it, and logs a warning each time. The status page shows it as "not set — e-mail step is skipped". Until now het OMC tried to send with an empty template and Notify NL refused it
- **`BRP_GEBRUIK_TESTADRES`** (default `false`) for test environments without a BRP connection (#264). When on, het OMC does not call BRP and sends every Berichtenbox letter to the Worth Systems test address ("Worth Systems t.a.v. OMC-test", Laan van Vredenoord 11, 2289 DA Rijswijk), so the letter flow can be tested up to the (test) printstraat. It logs a warning at startup and on every letter, and the status page marks it as not ok. It is refused in production: with `ASPNETCORE_ENVIRONMENT` `Production` or not set, het OMC does not start and no letter goes to the test address, so a test environment that uses it sets e.g. `Test`
- **No BSN in the Berichtenbox reference sent to Notify NL** (#265). The reference held the whole Open VTB CloudEvent, whose `data` carries the Bericht's `ontvanger` (the citizen's BSN) and `onderwerp`. It now keeps only the event's metadata (`specversion`, `id`, `source`, `type`, `subject`, `time`). The event `id` still tells a redelivery (not sent again) apart from a new event about the same Bericht (sent). References already in flight stay readable
- **No BSN in the response to Open Notificaties or in Sentry** (#267). Every processing result put the whole incoming payload into its description, which goes into the response and, on every event, into Sentry; for an Open VTB CloudEvent that included `data` with the citizen's BSN. A CloudEvent is now shown by its metadata only (`specversion`, `id`, `source`, `type`, `subject`, `time`), the same as in the reference to Notify NL (#265), so it can still be found in Open Notificaties by its `subject`. A payload `/Events/MijnZaken` rejects is described by its attribute names, without their values
- **No BSN or KVK number in Sentry.** Every register call sent its full URI and response to Sentry, and a failed one also put them into its error message; for an OpenKlant party search the URI holds the BSN or KVK number searched for. Runs of 8 or more digits (BSN, KVK number, vestigingsnummer) are now masked as `[…]` there, in the query string and the response alike, while the rest of the error stays readable. A Sentry `BeforeSend` and `BeforeBreadcrumb` mask them in everything else that reaches Sentry as well

## 2.3.2

- **Requires Open VTB 0.2.0; 0.1.0 is no longer supported.** A Bericht's `berichtType` is now a link to its BerichtType, so het OMC fetches that type and reads the Berichtenbox code (`mijnOverheidBerichtenboxType`) and the MOBB eligibility (`mijnOverheidBerichtenbox`) from it. `ZGW_WHITELIST_VTBMESSAGE_TYPES` still holds the same 8-character codes. A Bericht without a `berichtType` is dropped with a 2xx; a BerichtType that cannot be fetched is retried
- Every attachment of a Bericht now goes along: Open VTB 0.2.0 no longer has `isBerichtTypeBijlage`, so nothing is skipped on that flag
- Adds `((zaak.resultaat.resultaatType.omschrijvingGeneriek))` to the zaak afgesloten personalisation, next to the existing `((zaak.resultaat.resultaatType.omschrijving))`, so a template can show the citizen-friendly description of the result instead of the internal one. Both are now also available in the letter. Existing templates keep working unchanged
- **Changes which digital address is chosen**, in every scenario: an address linked to the zaak, then the partij's `voorkeursDigitaalAdres`, then an address with `isStandaardAdres`, then an address whose `referentie` is `portaalvoorkeur` (as Den Haag records it). In the last two an e-mail address wins over a phone number. An address that is none of these is no longer picked just for being the first e-mail address or phone number on file: such a partij now has no usable digital address (Worth-NL/notifynl#100)
- Fills `verdereActieOndernomen` on every klantcontact. In the Berichtenbox flow het OMC now runs the fallback before it registers the failed delivery, and it is `true` only when Notify NL accepted the next channel; a fallback that fails on the spot (no BRP address, a refused letter) gives `false`, the record that calls for manual follow-up. It is also `false` once a letter failed or any delivery succeeded. Every other flow sends `false`: het OMC takes no further action of its own there. OpenKlant versions before 2.18.0 ignore the field
- Cuts a klantcontact's `inhoud` to OpenKlant's 1000 characters in every flow, ending in three plain dots (`...`), instead of only in the Berichtenbox flow and without any mark. A longer message used to make the registration fail. A failed product delivery keeps its `Reden:` in full; the message text before it is shortened instead
- Fills `hoofdOnderwerpType` on the klantcontact: the zaaktype URL for zaak created, updated and closed and for taak toegewezen (the linked zaak's zaaktype), the BerichtType URL for the Berichtenbox flow and its e-mail and letter fallbacks, and the producttype URL for products. Open Product only gives the producttype's uuid, so that URL is built from `ZGW_ENDPOINT_OPENPRODUCTEN` (`…/producten/api/v1` becomes `…/producttypen/api/v1/producttypen/{uuid}`). It is an empty string when there is none. OpenKlant versions before 2.18.0 ignore the field

## 2.3.1

- Redesigns the `/status/flow` dashboard after the OMC3 "Stroom" view: fixed columns (Invoer → OMC → Uitvoer → Afleverbevestiging) with the registers in one row underneath, instead of an auto-laid-out graph whose lines crossed more with every scenario
- Merges Output Patronen and the checks into one OMC block: pick a flow and its row of checks lights up, in the order the scenario runs them, while registers and outputs it doesn't use are dimmed
- Clicking a check shows what it checks, where it is configured, what happens when it fails (206, 412 or skipped) and where it lives in the code, above its log
- Adds the Printstraat and Berichtenbox (MOBB) flows to the dashboard, with Printstraat and Logius Berichtenbox as outputs and the BerichtenAPI (OpenVTB) and DocumentenAPI as registers
- Traces the Berichtenbox (MOBB) flow: every check and every fallback (Berichtenbox → e-mail → letter via BRP) now shows up in the live trace. Previously a Bericht left no trace at all
- Calmer live trace: one dot per message that runs each line once. Steps that don't move the dot no longer take a full second, and the dot no longer restarts at every step, which made one message look like several
- Integrations that don't exist yet are hidden behind "Toon geplande koppelingen"; the Dagre layout dependency is removed
- The flow page is just the diagram with the live trace log beside it: the trace runs as soon as the page opens, and the introduction, the metrics bar (environment toggle, load, handling time, sparkline) and the trace/reset buttons are gone
- **The status dashboard is now opt-in.** Its pages and APIs (`/status`, `/status/flow`, `/status/scenarios`, `/status/stream`, `/status/trace/stream`) have no authentication, so they are only served with `DASHBOARD_ENABLED=true` and answer 404 otherwise. The Docker image only contains the dashboard when built with `--build-arg BUILD_DASHBOARD=true`. Environments that use the dashboard need both
- Keeps personal data out of the live trace stream: a failed register call's message carries the request URI (for an OpenKlant party search, with the BSN or KVK number in it) and the response body. Every trace detail is now scrubbed on its way out: no URI or response body, no query strings, long digit runs masked, length capped
- Updates the dashboard to Next.js 16.4.0 and pins KaTeX (pulled in by Mermaid) to 0.18.2 or later, clearing the critical and low npm audit findings in its runtime dependencies

## 2.3.0

- Adds the "product aangemaakt" scenario: a `producten`/`product`/`create` event from Open Product is fetched, checked against a product type whitelist, and e-mailed to every eigenaar of the product
- Organisations are now addressed by their name: when a partij has no surname, the organisation name fills `((klant.achternaam))`, so "Beste ((klant.voornaam)) ((klant.voorvoegselAchternaam)) ((klant.achternaam))" reads "Beste <bedrijfsnaam>" instead of "Beste " in every scenario
- An eigenaar with a `vestigingsnummer` is resolved to that vestiging in OpenKlant (`vestigingsnummer` scoped under its `kvk_nummer` via `subIdentificatorVan`), instead of to the organisation. Requires OpenKlant 2.16.0 or later
- Adds an Open Producten client (`ZGW_ENDPOINT_OPENPRODUCTEN`, `ZGW_AUTH_KEY_OPENPRODUCTEN`), including its masked-key, endpoint and connectivity rows on the status page
- Open Product is optional: every new variable may be left unset, and an empty `ZGW_ENDPOINT_OPENPRODUCTEN` switches the scenario off (status page shows it as disabled, product events are dropped with a 206). Existing deployments need no configuration changes to upgrade
- Adds `ZGW_WHITELIST_PRODUCTCREATE_IDS`, matched on the product type's `code` — Open Product has no `identificatie` field to whitelist on
- Resolves each eigenaar to an OpenKlant partij on its BSN or KVK number; an eigenaar's own UUID is Open Product's primary key and has no relation to OpenKlant
- Prefers the digital address a partij marked `portaalvoorkeur`, and restricts the address search to e-mail, so a partij whose preferred address is a phone number is no longer read as having no e-mail at all
- States the reason in the failed contactmoment (`Reden: …`): no e-mail address on file, a refusal or error from Notify NL, or the delivery status of a failed receipt. A failed contactmoment needs a partij, so an owner without one still ends the whole notification with a 206
- Registers a failed contactmoment per eigenaar who could not be notified; successful ones are written from the Notify NL afleverstatus callback, as with the other channels
- A partij that OpenKlant reports as not existing - for a BSN, KVK number or partij id - now aborts the notification with a 206 in every scenario, with a reason naming the kind of identifier (never its value). Previously the zaak scenarios answered 412, so Open Notificaties kept redelivering an event that could never succeed. OpenKlant being unreachable or erroring still answers 412 and is retried
- Notifies every eigenaar only once the product, its type, its publication state and all of its eigenaren have been validated — a failure in any of those notifies nobody

## 2.2.2

- Fixes letter notifications being sent with the SMS template: `LetterComponent`
- A letter notification whose template variable is unset now returns 412 and is redelivered by Open Notificaties, The service still starts without the letter templates, and e-mail, SMS, Berichtenbox and printstraat are unaffected
- Corrects environment variable names throughout the documentation: the BRP/Haal Centraal, KTO/Expoints and PostGuard integration pages documented variables the code never reads, so provisioning from them produced a silently degraded deployment. Scenario and architecture pages had drifted on objecttype, template and HTTP-pooling names
- Builds warning-free again: VSTHRD200 is disabled for test code, where the test naming convention makes an "Async" suffix noise, and two missing XML param tags were added to the `NotifyCallbackResponder` constructor

## 2.2.1

- Fixes the MijnZaken "zaak gemuteerd" outgoing CloudEvent to use the status's datumStatusGezet as its time, instead of the OMC's own processing time (or the case's laatstGemuteerd)

## 2.2.0

- Adds the print (printstraat) scenario: sends a pre-generated PDF letter triggered from an Objecten API object, registers the contactmoment from the delivery callback, and deletes the object afterwards
- Adds precompiled-letter sending to the Notify client, and records letters on the klantcontact as kanaal "brief"
- Treats Notify's validation-failed letter status as a delivery failure rather than a success
- Creates a missing OpenKlant partij on the fly instead of failing with a hard 412
- Threads the print request's originating object URL and the onderwerpobject's zaaktype onto its klantcontact
- Fixes a semaphore leak in HttpNetworkService: a failed HTTP call never released its permit, so repeated failures could exhaust the shared throttle and hang every subsequent outbound call until restart
- Fixes the MijnZaken "zaak geopend" filter so the natural-person check applies to a case's first opening too, instead of only once laatstGeopend is populated
- Rejects a MijnZaken hoofdObject whose last path segment is not a UUID, instead of deriving a "/" subject that was silently dropped further downstream
- Reports the MOBB scenario's permanent drops (empty message text, recipient without a BSN, message type not whitelisted) as a no-op success rather than a failure, so Open VTB no longer redelivers a Bericht that can never succeed
- Registers MessageBoxScenario in DI; a "berichten" notification threw instead of being handled

## 2.1.0

- Adds a "MijnZaken" endpoint that normalizes incoming ZGW CloudEvents/NotificationEvents and forwards them to MijnOverheid, with whitelist and natural-person filtering
- Adds support for zaak-geopend and zaak-verwijderd events (previously only zaak-gemuteerd was recognized from NotificationEvent-shaped input)
- Fixes MijnZaken payload binding, NotificationEvent field mapping, dataref format, and event timestamp accuracy so the endpoint works end-to-end
- Adds the configuration status dashboard (statically served React/Next.js SPA) with a live scenario-trace visualization
- Moves REST API documentation to the notifynl-api repository; page now redirects there
- Add MOBB (MijnOverheid Berichtenbox) scenario, with fallback to digitale post (email) and postal letter when Berichtenbox delivery isn't available or fails
- Fetch real attachment content from the Documenten API for MOBB/letter attachments, instead of forwarding the raw download URI
- Add letter fallback so a recipient with no digital address on file is no longer a hard failure
- Add letter template personalization and template ID resolution to match the real Notify NL MessageBoxLetter template

## 2.0.2

- Remove v1 workflow versioning: drop OpenKlant v1, OpenZaak v1/v2 distinction, and OMC_FEATURE_WORKFLOW_VERSION configuration
- Add integration test framework using WebApplicationFactory with launchSettings-based configuration and JWT token generation

## 2.0.1

* Adds documentation to a /docs folder to sync to gitbook
* Fix multiline changelog output in CI workflow

## 2.0.0

* Upgrades .net8.0 => to .net10.0
* Implements PostGuard endpoint to send encrypted pdfs unlockable with yivi wallets
* Renames all "Zhv" endpoints to "Zgw"

## 1.17.19

* Add custom GovUkNotify Client to accept extras when sending letters, and return 202 when confirm without reference.

## 1.17.18

* Add Keycloak logic and Brp/Haalcentraal logic with verbose logging for testing

## 1.17.17

* Add Test Endpoint for sending Letters through NotifyNL

## 1.17.16

* Remap Object to Expoints specific Payload

## 1.17.15

* Add New KTO implementation treating Kto as a notification

## 1.17.14

* First Clean-Up, Logs outgoing api calls to ZGW and there responses in Sentry, No longer fetches CaseStatus and it's Type twice, For Case Scenarios it checks if notification is expected earlier in the process

## 1.17.13

* Bugfix. Catches bugs in openklant and throws them

## 1.17.12

* Bugfix. Set relevant services to scoped to prevent race conditions

## 1.17.11

* Prevent possible race conditions by not using QueryBase

## 1.17.10

* Adds CaseResultType, And adds it to NotifyData in CaseClosedScenario

## 1.17.9

* Bugfix if the initiator role has no BSN, dont try to query the parties because openklant returns a list for some reason

## 1.17.8

* Bugfix Remove KTO Execution from ITelemetryService

## 1.17.7

* Bugfix Comparison was happening on Description instead of Reference, ActorId added

## 1.17.6

* Changes OpenKlant Variables in AppSettings to: "CodeObjectType": "zaak","CodeRegister": "open-zaak","CodeObjectTypeId": "uuid". According to ZGW standards.

## 1.17.5

* BUGFIX. Adds Escape Json Logic to building ContactMomentenJsonBody.

## 1.17.4

* Adds the body and subject of the notification to the ContactMoment.

## 1.17.3

* Fixes the functionality for the Case Created scenario to look at the triggering status's type for serialnumber (volgnummer) to be 1. If it is, the scenario "case created" will be triggered

## 1.17.2

* Makes preffered address ("voorkeursAdres") optional - if not filled this will require a digital reference to the zaak to allow notifications being sent.

## 1.17.1

* Changes Bsn to bsn because the queryparam doesnt allow for capitals.

## 1.17.0

* BREAKING CHANGE. Appsettings have changed because of unannounced change in open klant changing PartijIdentificator from a string to an Enum. This version will require openklant v2.12.0 or higher.

## 1.16.0

* BREAKING CHANGE. ZGW\_ENDPOINTS\_ need to include Http protocol. E.g. "https://openzaak.test.nl/zaken/api/v1"

## 1.15.8

* Adds environment variable OMC\_CONTEXT\_PATH to set a context path. Default empty string "".

## 1.15.7

* Adds contactmoment callback to documentation

## 1.15.6

* Adds documentation for Case Created scenario

## 1.15.5

* Bugfix Handle multiple roles some without inpBsn.

## 1.15.4

* Bugfix wrongful setting of Distribution Channel sometimes causing errors in Notify NL.

## 1.15.3

* Update DetermineDistributionChannel to check against "Telefoon" and "telefoonnummer" as digitalAddressType since OpenKlant v2.4.0.

## 1.15.2

* Update some documentation.

## 1.15.1

* Add more personal data to KTO call to Expoint. Makes breaking changes to Launchsettings.
See OMC - Documentation 1.1.2.1. Customizing profile. And mind the KTO\_ section.

## 1.15.0

* Introduce Customer Satisfaction Survey by Expoint. When configured sends survey on callback. Makes breaking changes to Launchsettings.
See OMC - Documentation 1.1.2.1. Customizing profile. And mind the KTO\_ section.

## 1.14.6

* Make digital address type comparison to case insensitive. To i.e. accept "Email" and "email" alike.

## 1.14.5

* Missing .image.tag update on chart added.

## 1.14.4

* Base64 decoding corrected for post-merge deployment.

## 1.14.3

* Further updates to test and build automation.

## 1.14.2

* Patches CVE-2024-21907 and consolidates dependencies

## 1.14.1

* Version numbering patch

## 1.14.0

* Adds the option to override someone's preferred digital address based on case number

## 1.13.2

* Updates to test and build automation.

## 1.13.1

* Update documentation (old paths).
* Cleaning up code (Generic naming of method, streamlining parameters).

