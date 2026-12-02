# ZGW Integratie

Het OMC integreert met de Nederlandse ZGW (Zaakgericht Werken) standaard, gedefinieerd door VNG Realisatie. ZGW beschrijft een set van API's voor zaakgericht werken bij overheidsinstanties.

---

## ZGW API's die het OMC gebruikt

| API | Doel | Authenticatie |
|---|---|---|
| **Open Notificaties** | Eventabonnementen en eventaflevering, ook van de CloudEvents van Open VTB | JWT (inkomend) |
| **Open Zaak** (Zaken) | Zaakgegevens, statussen, zaaktypen | JWT (uitgaand) |
| **Open Zaak** (Besluiten) | Besluiten, besluittypen | JWT (uitgaand) |
| **Open Klant** | Contactgegevens burgers, digitale adressen | API-sleutel (v2) |
| **Objecten** | Taken, berichten, KTO-objecten | API-sleutel |
| **ObjectTypen** | Objecttype-definities | API-sleutel |
| **Open Product** | Producten en producttypen, inclusief de eigenaren van een product | API-sleutel |
| **Open VTB** (Berichten) | Berichten en berichttypen voor de Berichtenbox (MOBB) | API-sleutel |
| **Contactmomenten / Klantinteracties** | Aflevergeschiedenis terugschrijven | JWT (uitgaand) |

### Vereiste versies

| Component | Versie | Waarvoor |
|---|---|---|
| **Open VTB** | 0.2.0 of hoger | Berichtenbox (MOBB): het berichttype is een aparte resource met de Berichtenbox-code en de MOBB-geschiktheid. 0.1.0 wordt niet meer ondersteund |
| **Open Klant** | 2.4.0 of hoger | `isStandaardAdres` bij de keuze van het digitale adres. Zonder dat veld slaat het OMC die stap over |
| **Open Klant** | 2.16.0 of hoger | Vestigingen als eigenaar van een product (`subIdentificatorVan`) |
| **Open Klant** | 2.18.0 of hoger | `hoofdOnderwerpType` en `verdereActieOndernomen` op het klantcontact. Oudere versies negeren deze velden; registratie werkt dan nog, maar zonder die twee |

---

## Sequentiediagram — Zaak aangemaakt/gewijzigd/afgesloten

```mermaid
sequenceDiagram
    participant ON as Open Notificaties
    participant OMC as OMC
    participant OZ as Open Zaak
    participant OK as Open Klant
    participant NL as NotifyNL

    ON->>OMC: POST /Events/Listen (status event)
    OMC->>OMC: JWT valideren + scenario bepalen
    OMC->>OZ: GET /zaken/{uuid}
    OZ-->>OMC: Zaakgegevens
    OMC->>OZ: GET /statussen/{uuid} + /statustypen/{uuid}
    OZ-->>OMC: Status + statustype
    OMC->>OK: GET /partijen (via BSN/KVK) met digitale adressen
    OK-->>OMC: E-mailadres / telefoonnummer
    OMC->>NL: GET /v2/notifications?reference=… (al eerder verstuurd?)
    NL-->>OMC: Nee
    OMC->>NL: POST /v2/notifications (met template + placeholders)
    NL-->>OMC: 201 Created
    OMC-->>ON: 201 Created (202 als het al eerder verstuurd was)

    Note over NL: Later, na de bezorging
    NL->>OMC: POST /Notify/Confirm (afleverstatus)
    OMC->>OK: POST /maak-klantcontact + /actorklantcontacten
    OK-->>OMC: 201 Created
    OMC-->>NL: 201 Created
```

---

## Sequentiediagram — Zaak gemuteerd naar MijnOverheid

```mermaid
sequenceDiagram
    participant ON as Open Notificaties
    participant OMC as OMC
    participant OZ as Open Zaak
    participant MO as MijnOverheid

    ON->>OMC: POST /Events/MijnZaken (status/zaak event)
    OMC->>OMC: JWT valideren + normaliseren naar CloudEvent
    OMC->>OZ: GET /zaken/{uuid} + /rollen (initiator)
    OZ-->>OMC: Zaakgegevens + rol
    OMC->>OZ: GET /statussen/{uuid} + /statustypen/{uuid}
    OZ-->>OMC: Status + statustype
    OMC->>OMC: Filters: natuurlijk persoon, whitelist, informeren, verouderd?
    OMC->>MO: POST CloudEvent (zaak-gemuteerd/geopend/verwijderd)
    MO-->>OMC: Statuscode (bijv. 204)
    OMC-->>ON: Doorgestuurde statuscode
```

Zie [MijnOverheid](../integraties/mijnoverheid.md) voor de volledige uitleg van gebeurtenistypen en filters.

---

## ZGW context

ZGW is de Nederlandse overheidsstandaard voor zaakgericht werken. De kernprincipes zijn:

- **Zaak** — een specifiek geval of verzoek dat door een overheidsinstantie wordt afgehandeld
- **Status** — de huidige fase in de afhandeling van een zaak
- **Besluit** — een formeel besluit gekoppeld aan een zaak
- **Klant** — een burger of organisatie die betrokken is bij een zaak
- **Contactmoment** — een registratie van een interactie met een klant

Het OMC fungeert als brug tussen deze ZGW-concepten en NotifyNL, waarbij alle notificatielogica wordt afgehandeld zonder dat NotifyNL directe toegang nodig heeft tot de ZGW-registraties.
