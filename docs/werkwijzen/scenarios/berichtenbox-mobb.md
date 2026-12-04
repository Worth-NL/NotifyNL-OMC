# Berichtenbox (MOBB)

Dit scenario stuurt een bericht uit OpenVTB (Open Verzend- en Toegangsbeheer Berichten, vanaf versie 0.2.0) door naar de MijnOverheid Berichtenbox (MOBB) van de burger. Lukt dat niet — de burger heeft geen MOBB-abonnement, het bericht is er niet geschikt voor, of de verzending mislukt — dan valt het OMC automatisch terug op digitale post (e-mail) en vervolgens op een brief.

> **Status:** dit scenario draagt in de code meerdere `First-version draft`/`TODO (unconfirmed)`/`TODO (nog speculatief)`-markeringen (o.a. de `codeObjecttype`/`codeRegister` van de Bericht-koppeling in OpenKlant, en of NotifyNL brief-verzending al productierijp is). Behandel dit hoofdstuk als een werkbeschrijving van de huidige implementatie, niet als een bevestigd, volledig productierijp contract.

---

## Inschakelen

De flow is **optioneel**. Een OMC zonder OpenVTB werkt zonder enige OpenVTB-variabele.

- **Uit (standaard):** `ZGW_ENDPOINT_OPENVTB` is leeg. Het OMC maakt dan geen enkele aanroep naar OpenVTB; de statuspagina toont de flow als *disabled*. Komt er toch een `nl.overheid.berichten.`-CloudEvent binnen (bijvoorbeeld door een achtergebleven abonnement op het `berichten`-kanaal), dan wordt het afgebroken met `206` en niet opnieuw aangeboden.
- **Aan:** stel `ZGW_ENDPOINT_OPENVTB` in, samen met `ZGW_AUTH_KEY_OPENVTB`, `ZGW_WHITELIST_VTBMESSAGE_TYPES`, `NOTIFY_TEMPLATEID_EMAIL_MESSAGEBOX` en `NOTIFY_TEMPLATEID_LETTER_MESSAGEBOX`.

## Triggercondities

Ook dit scenario komt binnen via Open Notificaties, maar niet als gewone notificatie (`kanaal`/`resource`/`actie`/`kenmerken`): het Berichten-component van Open VTB publiceert een [CloudEvent](https://github.com/cloudevents/spec), dat Open Notificaties aflevert op hetzelfde `POST /Events/Listen`-eindpunt. Herlevering na een fout is dus, net als bij de andere scenario's, die van Open Notificaties. Het OMC herkent een CloudEvent aan de aanwezigheid van `specversion`, `type`, `source` en `id`, en routeert het — vóórdat er ook maar geprobeerd wordt het als een gewone `NotificationEvent` te deserialiseren — op basis van het `type`-veld:

| Laag | Voorwaarde |
|---|---|
| Domeinroutering (`NotifyProcessor`) | `type` begint met `nl.overheid.berichten.` (Open VTB's Berichten-namespace) |
| Scenario zelf (`MessageBoxScenarioImplementation`) | `type` is exact `nl.overheid.berichten.bericht-gepubliceerd` |

Open VTB's Berichten-component kent op dit moment twee event-types: `bericht-geregistreerd` (bij het aanmaken, vóórdat het bericht per se al zichtbaar hoeft te zijn — bijvoorbeeld bij een toekomstige `publicatiedatum`) en `bericht-gepubliceerd` (zodra het bericht daadwerkelijk actief is). Alleen het laatste triggert verwerking; `bericht-geregistreerd` en elk toekomstig, nog niet bestaand type worden als veilige no-op behandeld (HTTP 202, niets verwerkt) in plaats van als fout — zodat een nieuw event-type dat Open VTB ooit toevoegt (Taken kent er bijvoorbeeld al 6) niet per ongeluk verkeerd wordt opgepikt.

Het OMC gebruikt uit het CloudEvent alleen `type` en `subject` (het Bericht-UUID); daarmee haalt het het volledige bericht bij OpenVTB op. In `data` zet Open VTB het `onderwerp`, de `publicatiedatum` en de `ontvanger` van het bericht, dus de BSN van de burger. Het OMC leest `data` niet en neemt het ook niet mee in de `reference` naar NotifyNL (zie [Niet twee keer versturen](#nooit-twee-keer-versturen)).

### Voorbeeld payload

```json
{
  "specversion": "1.0",
  "type": "nl.overheid.berichten.bericht-gepubliceerd",
  "source": "urn:nld:oin:123456789000:openvtb",
  "subject": "55555555-5555-5555-5555-555555555555",
  "id": "66666666-6666-6666-6666-666666666666",
  "time": "2026-01-15T10:30:00Z",
  "dataref": null,
  "datacontenttype": "application/json",
  "data": {
    "onderwerp": "Uw aanvraag is in behandeling",
    "publicatiedatum": "2026-01-15T10:30:00Z",
    "ontvanger": "urn:nld:bsn:nummer:123456789"
  }
}
```

---

## Verwerkingslogica

### Stap 1 — Bericht-UUID en volledig bericht ophalen

Het OMC leest het Bericht-UUID uit `subject` en haalt het volledige bericht op bij OpenVTB (`GET {ZGW_ENDPOINT_OPENVTB}/berichten/{uuid}`). Ontbreekt `subject`, of is het geen geldige UUID, dan wordt verwerking afgebroken.

Daarna haalt het OMC het berichttype op waar het bericht naar verwijst (`GET` op de URL in `berichtType`). Sinds Open VTB 0.2.0 staan de Berichtenbox-code (`mijnOverheidBerichtenboxType`) en de MOBB-geschiktheid (`mijnOverheidBerichtenbox`) op het berichttype, niet meer op het bericht. Heeft het bericht geen `berichtType`, dan wordt het verworpen (2xx, `Dropped: ...`). Mislukt het ophalen van het berichttype, dan is dat een fout en biedt Open Notificaties het CloudEvent opnieuw aan.

### Stap 2 — Berichttekst-check

Is `berichtTekst` leeg of ontbrekend, dan wordt het bericht zonder verdere verwerking (en zonder terugval) verworpen. Net als bij het niet-actiegevende event-type hierboven levert dit een **2xx** op en geen fout: de situatie is permanent, dus Open Notificaties moet het CloudEvent niet opnieuw aanbieden. De reden staat in de responsbody (`Dropped: ...`) en wordt als waarschuwing gelogd.

### Stap 3 — Ontvanger-BSN ontleden

`ontvanger` moet een BSN-draagbare URN zijn (bevat een `:bsn:XXXXXXXXX`-segment). Alleen BSN wordt op dit moment ondersteund; een andere of onherkenbare URN breekt de verwerking af zonder terugval — ook dit is permanent en levert dus een 2xx met `Dropped: ...` op.

### Stap 4 — Klant/partij opzoeken

Het OMC zoekt de partij op via OpenKlant aan de hand van de BSN — net als bij de printstraat is een digitaal adres hierbij **niet vereist** (`requireDigitalAddress: false`): een burger zonder e-mailadres of telefoonnummer kan alsnog via de brief-terugval bereikt worden.

Ook dit scenario garandeert niet dat er al een partij voor deze burger bestaat in OpenKlant — een Berichtenbox-bericht kan het eerste contact zijn dat het OMC ooit met deze burger heeft. Bestaat de partij nog niet, dan maakt het OMC deze zelf aan (kale partij, `soortPartij: persoon`, uitsluitend voorzien van de BSN-`partijIdentificator`) en zoekt vervolgens opnieuw op (`createIfMissing: true`) — dit voorkomt dezelfde eerdere harde 412-mislukking die ook bij de printstraat gold, en geldt zowel bij de eerste verwerking als bij de heropzoeking vanuit een terugval-callback (zie [Terugvalketen](#terugvalketen) hieronder).

### Stap 5 — Whitelist-check

```
ZGW_WHITELIST_VTBMESSAGE_TYPES bevat berichttype.mijnOverheidBerichtenboxType, of staat op *
```

De whitelist werkt dus op de Berichtenbox-code van 8 tekens van het berichttype, niet op de URL. Diezelfde code gaat ook als berichttype mee naar NotifyNL/Logius.

Deze check geldt **ongeacht kanaal** — ook een terugval naar e-mail of brief wordt tegengehouden als het berichttype niet is toegestaan. Een afwijzing door de whitelist is, net als bij de zaaktype-whitelists van de overige scenario's, geen fout maar een bewuste afbreking: 2xx met `Dropped: ...`, dus geen herlevering. Net als bij de overige zaaktype-whitelists in het OMC betekent een **lege** waarde dat *niets* wordt toegestaan (niet "alles"): zonder deze variabele expliciet te zetten (naar `*` of een kommagescheiden lijst van berichttypes) verwerkt dit scenario dus geen enkel bericht.

### Stap 6 — MOBB-geschiktheid

Is het berichttype niet gemarkeerd als geschikt voor de Berichtenbox (`mijnOverheidBerichtenbox: false` op het berichttype), dan slaat het OMC de MOBB-verzending helemaal over en gaat direct naar de [digitale-post/brief-terugval](#terugvalketen).

### Stap 7 — Verzending via MOBB

Is het bericht wel MOBB-geschikt:

1. Het OMC bouwt een gecomprimeerde, Base64-gecodeerde `reference` (de metadata van het CloudEvent + Bericht-UUID + partij-UUID) en controleert of het bericht niet al verstuurd is (zie [Nooit twee keer versturen](#nooit-twee-keer-versturen)).
2. Maximaal 2 bijlagen worden opgehaald bij de Documenten API. Is een bijlage onbruikbaar, dan gaat het bericht niet weg (zie [Bijlagen](#bijlagen)).
3. Het OMC verstuurt het bericht via NotifyNL's MOBB-kanaal, met de berichttekst precies zoals die in Open VTB staat: het OMC voegt er niets aan toe (#281).

Het directe antwoord van NotifyNL zegt alleen of NotifyNL de verzending heeft aangenomen; of het bericht in de Berichtenbox aankomt, blijkt pas minuten later uit de afleverstatus-callback. Neemt NotifyNL de verzending niet aan (5xx, 429, 401, 400), dan staat er niets in de queue van NotifyNL en is het bericht nooit bij Logius geweest. Het OMC valt dan **niet** terug op e-mail of brief, maar geeft een fout terug, zodat Open Notificaties het CloudEvent opnieuw aflevert, net als bij de andere scenario's. De controle uit [Nooit twee keer versturen](#nooit-twee-keer-versturen) maakt dat veilig. Er wordt geen contactmoment aangemaakt.

Wordt de verzending geaccepteerd, dan antwoordt het OMC Open Notificaties met `201 Created` en wacht het op de asynchrone afleverstatus-callback van NotifyNL voordat een contactmoment wordt geregistreerd. Dat geldt ook voor de e-mail of brief van de terugvalketen. Verstuurt het OMC niets nieuws (een event-type dat geen actie vraagt, een verworpen bericht, een bericht dat al verstuurd was, of een onbruikbare bijlage waarvoor een mislukt klantcontact is geregistreerd), dan is het antwoord `202 Accepted`.

---

## Nooit twee keer versturen

Hetzelfde Bericht kan het OMC vaker dan eens bereiken: Open Notificaties levert het CloudEvent opnieuw af na een fout, of NotifyNL stuurt een afleverstatus-callback opnieuw (tot 5 keer, om de 5 minuten) als het OMC daar een fout op teruggeeft. Vóór elke verzending (MOBB, e-mail en brief) vraagt het OMC daarom eerst bij NotifyNL na of er al een notificatie van dezelfde soort (`messagebox`, `email` of `letter`) met precies dezelfde `reference` bestaat. De `reference` bevat alleen de metadata van het CloudEvent (`specversion`, `id`, `source`, `type`, `subject` en `time`, nooit `data`), het Bericht, de partij en de kanaalvlaggen. Dezelfde stap van hetzelfde event levert dus altijd dezelfde `reference` op, terwijl een nieuw event over hetzelfde Bericht (een ander `id`) wel opnieuw verstuurd wordt.

- **Bestaat al:** het OMC verstuurt niets en antwoordt met succes (`Already sent: ...`). De afleverstatus-callback van die eerdere verzending regelt de rest van de keten.
- **Bestaat niet:** het OMC verstuurt zoals gewoonlijk.
- **Navragen lukt niet:** het OMC verstuurt niet blind, maar geeft een fout terug, zodat het later opnieuw geprobeerd wordt.

Mislukt na een terugval het registreren van het contactmoment, dan krijgt NotifyNL een fout terug en stuurt het de callback opnieuw. Bij die nieuwe poging vindt het OMC de al verstuurde e-mail of brief, verstuurt het niets en registreert het alleen het contactmoment alsnog.

Dit vangt herleveringen af, niet twee leveringen die binnen dezelfde (milli)seconden binnenkomen. Dat gebeurt alleen bij een dubbel abonnement in Open Notificaties. NotifyNL bewaart notificaties 7 dagen; een herlevering daarna zou niet meer herkend worden.

---

## Terugvalketen

Berichtenbox kent, anders dan de andere scenario's, een keten van tot drie kanalen in plaats van één bepaald kanaal:

```
MOBB  →  digitale post (e-mail)  →  brief
```

Deze keten wordt op twee verschillende momenten doorlopen:

1. **Direct**, binnen de eerste verwerking — als het bericht niet geschikt is voor MOBB (stap 6 hierboven).
2. **Asynchroon**, vanuit NotifyNL's afleverstatus-callback (`POST /Notify/Confirm`) — als een *eerder geaccepteerde* verzending (MOBB of e-mail) uiteindelijk toch niet is afgeleverd. Omdat de `reference` bewust alleen het Bericht-UUID bevat (niet de BSN — zelfde overweging als bij de reguliere `NotifyReference`), herleidt het OMC bij deze callback de ontvanger opnieuw via OpenVTB/OpenKlant. Ook déze heropzoeking gebruikt `createIfMissing: true` — dit kan immers evengoed de eerste keer zijn dat het OMC deze burger herleidt.

### Digitale post (e-mail)

Is `NOTIFY_TEMPLATEID_EMAIL_MESSAGEBOX` niet ingesteld, dan gebruikt deze gemeente de e-mailstap niet: het OMC slaat die over en gaat direct naar de brief-terugval, zonder (gefaald) contactmoment voor de e-mailstap en met de vlag "was een mislukte notificatie" uit. Elke keer komt er een waarschuwing in de log. Heeft de partij geen e-mailadres in OpenKlant, dan gaat het OMC eveneens direct naar de brief-terugval, ook zonder contactmoment voor de e-mailstap, maar met `wasNotificatie` aan: de gemeente verstuurt wel e-mails, dus de brief kan de burger vragen een e-mailadres op te geven (#283). Is er wel een e-mailadres, dan verstuurt het OMC een e-mail met template `NOTIFY_TEMPLATEID_EMAIL_MESSAGEBOX` en personalisatie `klant.voornaam`/`klant.voorvoegselAchternaam`/`klant.achternaam`, plus `wasMOBB` met dezelfde betekenis als in de brief (zie hieronder), zodat de template de burger kan vertellen dat hij de Berichtenbox kan aanzetten. Een template die `wasMOBB` niet gebruikt, werkt ook: NotifyNL negeert personalisatie die hij niet nodig heeft. Meldt de afleverstatus-callback dat deze e-mail niet is afgeleverd, dan valt het OMC verder terug op de brief — met de vlag "was een mislukte notificatie" aan (zie hieronder). Weigert NotifyNL de e-mail omdat het e-mailadres ongeldig is, dan gaat het OMC altijd door naar de brief, want opnieuw proberen maakt het adres niet geldig. De brief krijgt `wasNotificatie` aan, zodat de burger gevraagd kan worden het e-mailadres te verbeteren, en het OMC registreert een gefaald contactmoment voor de e-mail (kanaal e-mail) met `Reden: het e-mailadres is ongeldig` (#283).

Neemt NotifyNL de e-mail om een andere reden niet aan, of is NotifyNL niet bereikbaar, dan hangt het af van waar de e-mail vandaan kwam:

- **Binnen de eerste verwerking:** het OMC geeft een fout terug en Open Notificaties levert het CloudEvent opnieuw af. Een technisch probleem bij NotifyNL kost de burger zo geen papieren brief. Er komt (nog) geen contactmoment.
- **Vanuit de afleverstatus-callback** (MOBB is mislukt): niemand levert dit opnieuw af, want een mislukte terugval laat de callback niet mislukken. Eerst kijkt het OMC nog één keer bij NotifyNL of de e-mail er onder dezelfde referentie toch is: NotifyNL slaat een notificatie op voordat hij antwoordt, dus na een time-out of een 5xx kan de e-mail alsnog weggaan. Is hij er, dan stuurt het OMC geen brief en regelt de afleverstatus van de e-mail de rest. Lukt ook die controle niet, dan probeert het OMC toch de brief. Anders gaat het OMC door naar de brief, liever dan dat er niets gebeurt, met `wasNotificatie` uit: de e-mail is nooit verstuurd. De burger wilde de e-mail wel en de gemeente wilde hem versturen, dus het OMC registreert een gefaald contactmoment voor de e-mail met `Reden: de notificatie kon door een technische fout niet worden verstuurd` (#283).

Zo'n gefaald e-mailcontactmoment heeft `verdereActieOndernomen` aan als de brief is verstuurd, en uit als ook de brief niet lukte, voor handmatige opvolging. Het OMC registreert het pas als vaststaat hoe het met de brief afliep: binnen de eerste verwerking levert Open Notificaties een mislukte brief opnieuw af, en dan wacht de registratie daarop. Het wordt één keer geregistreerd, ook als het CloudEvent opnieuw wordt afgeleverd.

### Brief

Anders dan bij de overige brief-verzendingen in het OMC (die het postadres uit OpenKlant halen) haalt deze terugval het postadres op bij **BRP** (Basisregistratie Personen, via Haal Centraal) — BRP is voor déze use case de bedoelde bron voor postadressen. Levert BRP geen bruikbaar adres (geen `adresregel1`), dan kan er geen brief verstuurd worden en stopt de keten hier zonder verdere terugval.

Voor testomgevingen zonder BRP-koppeling is er `BRP_GEBRUIK_TESTADRES` (standaard `false`). Staat die aan, dan roept het OMC BRP niet aan en gaat de brief naar het testadres van Worth Systems ("Worth Systems t.a.v. OMC-test", Laan van Vredenoord 11, 2289 DA Rijswijk), zodat de brief tot en met de (test)printstraat getest kan worden. Elke keer komt er een waarschuwing in de log. Wordt geweigerd in productie: staat `ASPNETCORE_ENVIRONMENT` op `Production` of is hij niet gezet, dan start het OMC niet (en gaat er geen brief naar het testadres). Zet in een testomgeving dus bijvoorbeeld `ASPNETCORE_ENVIRONMENT=Test`.

De brief wordt, zoals bij de klassieke ZGW-scenario's, **template-gebaseerd** verstuurd (`NOTIFY_TEMPLATEID_LETTER_MESSAGEBOX`/`MessageBoxLetter` — NotifyNL rendert de brief zelf uit de personalisatie) — dit is dus **niet** hetzelfde verzendmechanisme als de printstraat's *precompiled*-PDF-verzending (zie [Print (printstraat)](print-printstraat.md)). Eventuele bijlagen van het oorspronkelijke bericht worden wel meegestuurd (als ruwe Base64-inhoud, niet in de `{file, filename}`-vorm die MOBB gebruikt).

Personalisatie-velden (bevestigd tegen een live 400-respons van de template zelf):

| Veld | Bron |
|---|---|
| `address_line_1` | BRP `aanschrijfwijze.naam` (of `aanhef`/`gebruikInLopendeTekst` als terugval) |
| `address_line_2` | BRP `adresregel1` |
| `address_line_3` | BRP `adresregel2` |
| `address_line_4` | BRP `adresregel3`, alleen aanwezig als BRP deze regel levert |
| `address_line_4` óf `address_line_5` | BRP `land.omschrijving`, alleen aanwezig als BRP deze levert — hergebruikt index 4 als `adresregel3` ontbrak, anders index 5 |
| `bericht` | De oorspronkelijke berichttekst (`berichtTekst`) — alleen de tekst, geen apart onderwerp-veld |
| `wasMOBB` | `true` alleen als Logius de Berichtenbox weigerde met `NietActiefOfGeabonneerd` (geen Berichtenbox of geen abonnement), zodat alleen dan in de brief staat dat de burger de Berichtenbox kan aanzetten. Ook na een mislukte e-mail daartussen: de referentie van die e-mail onthoudt het. `false` bij elke andere reden, bij een berichttype dat niet voor de Berichtenbox is en bij een brief zonder voorafgaande Berichtenbox-poging (#282) |
| `wasNotificatie` | `true` als een digitale-post (e-mail) poging hieraan voorafging en mislukte, of als de burger geen of een ongeldig e-mailadres heeft terwijl de gemeente wel e-mails verstuurt, zodat de brief kan vragen het e-mailadres op te geven of te verbeteren (#283). `false` als NotifyNL de e-mail om een andere reden niet aannam en als de gemeente geen e-mailtemplate heeft ingesteld |

Mislukt de brief-verzending (synchroon of via callback), dan bestaat er geen verdere terugval — dit is het laatste kanaal in de keten.

#### Brief zonder oplegbrief

Een gemeente die geen oplegbrief wil, zet `BERICHTENBOX_BRIEF_ZONDER_OPLEGBRIEF` aan (standaard uit, dus voor de overige gemeenten verandert er niets). De brief voor een bericht **met** bijlagen is dan de bijlage zelf:

- Het OMC stuurt de PDF('s) naar het **precompiled**-endpoint van NotifyNL, net als de printstraat, in plaats van via `NOTIFY_TEMPLATEID_LETTER_MESSAGEBOX`. Er wordt dus geen oplegbrief gegenereerd en er is geen personalisatie.
- Heeft het bericht twee bijlagen, dan stuurt het OMC ze allebei mee (`contents`) en voegt NotifyNL ze in de volgorde van het bericht samen tot één brief.
- Een bericht **zonder** bijlagen heeft niets om als brief te drukken. Het krijgt **geen** brief, ook niet de brief met oplegbrief hierboven: de gemeente heeft gekozen voor brieven zonder oplegbrief. In plaats daarvan registreert het OMC een mislukt klantcontact (kanaal brief) met de reden en `verdereActieOndernomen` op `false`, zodat een medewerker het handmatig kan oppakken. Gebeurt dit na een mislukte e-mail (via de afleverstatus), dan staat de reden in het klantcontact van die mislukte e-mail.
- Verder blijft alles hetzelfde: nooit zonder bijlagen (zie [Bijlagen](#bijlagen)), niet twee keer versturen, en het klantcontact via de afleverstatus.

> ⚠️ **Waarschuwing:** Door deze instelling op `true` te zetten, haalt het OMC het juiste adres niet meer op bij de BRP en laat het alle informatie van het oorspronkelijke bericht vallen, ten gunste van het blind versturen van PDF's naar de printstraat in de hoop dat ze op het juiste adres aankomen. Dit slaat alle WMEBV-compliancecontroles over die het OMC normaal uitvoert. Het OMC kan niet verantwoordelijk worden gehouden voor verkeerd bezorgde brieven en/of onjuiste contactmomenten als deze instelling aan staat, omdat het adres op de brieven buiten zijn controle ligt. Een precompiled brief heeft geen apart adres: NotifyNL leest het uit het adresvenster op de eerste pagina van de eerste bijlage. Ontbreekt het adres of is het niet leesbaar, dan keurt NotifyNL de brief af (`validation-failed`) en volgt er een mislukt klantcontact; een verkeerd of verouderd adres merkt het OMC niet op. Bij het opstarten komt deze waarschuwing in de log.

---

## Contactmoment-registratie

Net als bij de overige scenario's wordt een contactmoment alleen geregistreerd bij een definitieve afleverstatus (`Success` of `Failure`), gedreven door NotifyNL's afleverstatus-callback — nooit bij tussentijdse/informatieve statussen.

### Afleverstatus en reden

De afleverstatus (`status`) beslist; de reden (`detailed_status_code`, bij de Berichtenbox de VerwerkingsCode van Logius) telt alleen als het bericht níet is afgeleverd (#262):

1. **`delivered`:** een geslaagd contactmoment, klaar. Wat de reden ook is: Logius telt een bericht dat met een waarschuwing is afgeleverd ("Verwerkt - waarschuwing", bijvoorbeeld "PDF niet ondersteund") als succesvol verwerkt.
2. **Niet afgeleverd:** het OMC gaat door met de terugval (e-mail en/of brief) en registreert een mislukt contactmoment, met `verdereActieOndernomen` op `true` als het volgende kanaal is ingezet.
3. **Behalve `NietActiefOfGeabonneerd`** (geen Berichtenbox of geen abonnement): geen contactmoment voor de Berichtenbox; de terugval gaat gewoon door en registreert zijn eigen contactmoment. Kan het volgende kanaal niet worden ingezet (bijvoorbeeld geen BRP-adres), dan registreert het OMC tóch het mislukte contactmoment, met `verdereActieOndernomen` op `false`, zodat een medewerker het kan oppakken.
4. **Behalve `BerichtBestaatAl`:** de burger heeft het bericht al. Geen terugval en geen contactmoment.

Elke andere reden, en geen reden, valt onder regel 1 of 2. Ook `virus-scan-failed` (een virus in een bijlage, reden `virus-detected`) telt als niet afgeleverd (#282); voorheen negeerde het OMC die status. De status en de reden van de callback staan in de `metadata` van het contactmoment als `notifyStatus` en `notifyReden`, als ze bekend zijn.

- `kanaal` volgt het daadwerkelijk gebruikte NotifyNL-kanaal: `Mobb`, `Email` of `Brief`.
- `onderwerp` staat er precies zoals het binnenkomt, zonder label ervoor (#281). Welk kanaal het was, staat in `kanaal`; of er een volgend kanaal is ingezet, in `verdereActieOndernomen`.
- `onderwerpobject` verwijst naar het Bericht zelf via `VARIABLES_OPENKLANT_CODEOBJECTTYPE_BERICHT`/`CODEREGISTER_BERICHT` — deze twee zijn, anders dan de `zaak`/`open-zaak`-constanten elders, nog **niet bevestigd** tegen een echte OpenKlant-omgeving.
- `verdereActieOndernomen` geeft aan of het OMC na dit contact zelf nog een ander kanaal heeft ingezet. Bij een mislukte MOBB- of e-mailaflevering voert het OMC eerst de terugval uit en registreert het daarna pas het contactmoment: `true` als NotifyNL de e-mail of brief daarna heeft aangenomen, `false` als die terugval meteen mislukte (geen BRP-adres, brief geweigerd, ontvanger niet opnieuw te herleiden). `false` geldt ook bij een mislukte brief (geen kanaal meer over) en bij elke geslaagde aflevering. Een `false` na een mislukte aflevering vraagt dus om handmatige opvolging.
- `hoofdOnderwerpType` is de URL van het berichttype (`berichtType` op het bericht). Dat geldt ook voor de contactmomenten van de terugval naar e-mail en brief.
- Bij een in de Berichtenbox afgeleverd bericht zijn `onderwerp` en `inhoud` het `onderwerp` en de `berichtTekst` van het bericht, opnieuw opgehaald bij Open VTB (#280). NotifyNL bewaart de inhoud van Berichtenbox-berichten niet en geeft alleen een melding terug dat het die niet kent. Kan het bericht niet worden opgehaald, dan krijgt het klantcontact de vaste teksten (zie [Overzicht](overzicht.md)) en wordt het toch geregistreerd. Voor de e-mail en brief van de terugvalketen komen onderwerp en inhoud gewoon van NotifyNL.
- `inhoud` wordt afgekapt op 1000 tekens, eindigend op `...`.

---

## Bijlagen

Bijlagen (`bijlagen` op het Bericht) worden op volgorde opgehaald bij de Documenten API, tot maximaal 2 (er is geen prioriteits-/volgordeveld, dus de volgorde van de bron wordt vertrouwd). Open VTB 0.2.0 kent geen `isBerichtTypeBijlage` meer, dus elke bijlage telt mee. Een Bericht zonder bijlagen gaat gewoon weg, via elk kanaal.

**Een Bericht gaat nooit zonder zijn bijlagen weg**, niet in de Berichtenbox en niet als brief (#271). Een bijlage is onbruikbaar als:

- ze niet naar een informatieobject verwijst: de URN ontbreekt of bevat geen UUID;
- het ophalen van de documentmetadata of -inhoud mislukt: de Documenten API is onbereikbaar, geeft een fout (bijvoorbeeld 404 als het document niet bestaat, of 403 door het vertrouwelijkheidsniveau), de downloadlink is geen URL of de respons is niet te lezen;
- het document geen inhoud heeft, of (alleen voor de Berichtenbox, die een bestandsnaam nodig heeft) geen bestandsnaam.

Wat er dan gebeurt, hangt af van de fout en van waar de verzending vandaan kwam:

- **Fout die voorbijgaat** (de Documenten API onbereikbaar, een 5xx, een 408, een 429 of een time-out), rechtstreeks na de CloudEvent: de notificatie mislukt en Open Notificaties levert de CloudEvent opnieuw af.
- **Fout die bij een nieuwe poging niet verandert** (elk ander geval hierboven), rechtstreeks na de CloudEvent: er wordt niets verstuurd, maar een mislukt klantcontact geregistreerd (kanaal Berichtenbox of brief) met `verdereActieOndernomen` op `false`.
- **Na een mislukte bezorging** (de callback van NotifyNL meldt dat de Berichtenbox of de e-mail niet is aangekomen), bij elke fout: er wordt geen brief verstuurd, omdat niets die callback-fallback opnieuw aflevert. Het klantcontact van de mislukte bezorging krijgt `verdereActieOndernomen` op `false`.

De `inhoud` van het klantcontact noemt steeds de bijlage (het informatieobject, of het volgnummer in het Bericht als die er geen noemt) en de reden, bijvoorbeeld:

> Het bericht is niet in de Berichtenbox geplaatst, omdat bijlage (informatieobject) 5555… niet kon worden gebruikt: het document bestaat niet (meer) in de Documenten API (HTTP 404). Handmatige opvolging nodig.

Zo kan een medewerker het in alle gevallen handmatig oppakken. Mislukt het registreren van dat klantcontact, dan geeft het OMC een fout terug en levert Open Notificaties de CloudEvent opnieuw af. Zo'n mislukt klantcontact wordt maar één keer geregistreerd: een opnieuw afgeleverde CloudEvent vindt het eerder geregistreerde klantcontact terug en maakt dat af, in plaats van een tweede aan te maken.

De bijlagen worden pas opgehaald nadat het OMC heeft vastgesteld dat het bericht niet al verstuurd is. Een CloudEvent die opnieuw wordt afgeleverd nadat het bericht al de deur uit is, faalt dus niet en levert geen mislukt klantcontact op, ook niet als de bijlage inmiddels verwijderd of onbereikbaar is.

De daadwerkelijke bestandsinhoud wordt in een tweede aparte aanroep opgehaald — de metadata-respons van de Documenten API levert voor `inhoud` een downloadlink, niet de bytes zelf.

---

## Vereisten samengevat

| Conditie | Waarde |
|---|---|
| `ZGW_ENDPOINT_OPENVTB` / `ZGW_AUTH_KEY_OPENVTB` | Ingesteld — een lege `ZGW_ENDPOINT_OPENVTB` schakelt de flow uit (zie [Inschakelen](#inschakelen)) |
| `ZGW_WHITELIST_VTBMESSAGE_TYPES` | Bevat de `mijnOverheidBerichtenboxType` van het berichttype, of staat op `*` — **leeg laten blokkeert alle berichten** |
| `bericht.berichtType` | Verwijst naar een bestaand berichttype |
| CloudEvent `type` | `nl.overheid.berichten.bericht-gepubliceerd` |
| `bericht.ontvanger` | BSN-URN (andere identificatietypes nog niet ondersteund) |
| `bericht.berichtTekst` | Niet leeg |
| Burger heeft contactgegevens | Niet vereist voor MOBB/e-mail — brief-terugval vereist wel een bruikbaar BRP-adres |

---

## Berichtstructuur (OpenVTB API)

```json
{
  "url": "https://openvtb.mijnstad.nl/api/v1/berichten/55555555-5555-5555-5555-555555555555",
  "urn": "urn:nld:oin:123456789000:bericht:55555555-5555-5555-5555-555555555555",
  "uuid": "55555555-5555-5555-5555-555555555555",
  "onderwerp": "Uw aanvraag is in behandeling",
  "berichtTekst": "Er is een nieuw bericht voor u beschikbaar.",
  "publicatiedatum": "2026-01-15T10:30:00Z",
  "referentie": "OMC-TEST-0001",
  "ontvanger": "urn:nld:bsn:nummer:123456789",
  "berichtType": "https://openvtb.mijnstad.nl/berichten/api/v1/berichttypen/88888888-8888-8888-8888-888888888888",
  "berichtTypeUrn": "urn:nld:oin:123456789000:berichttype:88888888-8888-8888-8888-888888888888",
  "bijlagen": [
    {
      "informatieObject": "urn:nld:oin:123456789000:uuid:77777777-7777-7777-7777-777777777777",
      "omschrijving": "bijlage.pdf"
    }
  ]
}
```

Het berichttype waar `berichtType` naar verwijst:

```json
{
  "url": "https://openvtb.mijnstad.nl/berichten/api/v1/berichttypen/88888888-8888-8888-8888-888888888888",
  "uuid": "88888888-8888-8888-8888-888888888888",
  "handelingsPerspectief": "informatie_krijgen",
  "mijnOverheidBerichtenbox": true,
  "mijnOverheidBerichtenboxType": "STATUSWZ",
  "verantwoordelijkeOrganisatie": "urn:nld:oin:123456789000"
}
```

---

## Templateplaceholders

MOBB zelf verstuurt de ruwe berichttekst (geen `((placeholder))`-template). Alleen de twee terugvalkanalen zijn template-gebaseerd:

| Kanaal | Template-variabele | Placeholders |
|---|---|---|
| Digitale post (e-mail) | `NOTIFY_TEMPLATEID_EMAIL_MESSAGEBOX` | `((klant.voornaam))`, `((klant.voorvoegselAchternaam))`, `((klant.achternaam))` |
| Brief | `NOTIFY_TEMPLATEID_LETTER_MESSAGEBOX` | `((address_line_1))`…`((address_line_5))`, `((bericht))`, `((wasMOBB))`, `((wasNotificatie))` — zie [Brief](#brief) hierboven |

---

## Relevante omgevingsvariabelen

| Variabele | Beschrijving |
|---|---|
| `ZGW_ENDPOINT_OPENVTB` | Basis-URL van OpenVTB — ook vereist wanneer MOBB niet gebruikt wordt |
| `ZGW_AUTH_KEY_OPENVTB` | API-sleutel voor OpenVTB — ook vereist wanneer MOBB niet gebruikt wordt |
| `ZGW_WHITELIST_VTBMESSAGE_TYPES` | Toegestane Berichtenbox-codes (`mijnOverheidBerichtenboxType`) — leeg = alles geblokkeerd |
| `NOTIFY_TEMPLATEID_EMAIL_MESSAGEBOX` | NotifyNL template-UUID voor de digitale-post (e-mail) terugval. Niet ingesteld: de e-mailstap wordt overgeslagen |
| `NOTIFY_TEMPLATEID_LETTER_MESSAGEBOX` | NotifyNL template-UUID voor de brief-terugval |
| `VARIABLES_OPENKLANT_CODEOBJECTTYPE_BERICHT` | `codeObjecttype` voor de onderwerpobject-koppeling naar het Bericht (nog niet bevestigd in OpenKlant) |
| `VARIABLES_OPENKLANT_CODEREGISTER_BERICHT` | `codeRegister` voor diezelfde koppeling |
| `VARIABLES_PARTIJIDENTIFICATOR` | `codeSoortObjectId` van de BSN-partijIdentificator, zowel bij het opzoeken als (indien nodig) het aanmaken van de partij (standaard: `bsn`) |
| `VARIABLES_OPENKLANT_CODEOBJECTTYPE_PARTIJ` | `codeObjecttype` gebruikt bij het aanmaken van een ontbrekende partij (standaard: `natuurlijk_persoon`) |
| `VARIABLES_OPENKLANT_CODEREGISTER_PARTIJ` | `codeRegister` gebruikt bij het aanmaken van een ontbrekende partij (standaard: `brp`) |

De brief-terugval vereist daarnaast een werkende BRP/Haal Centraal-configuratie (`BRP_*`/`KEYCLOAK_*`, sectie "BRP / Haal Centraal"), of in een testomgeving `BRP_GEBRUIK_TESTADRES=true` — zie [Omgevingsvariabelen](../../configuratie/omgevingsvariabelen.md) voor de volledige lijst.
