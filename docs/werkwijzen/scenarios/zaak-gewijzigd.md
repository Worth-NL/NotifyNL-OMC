# Zaak gewijzigd

Dit scenario wordt geactiveerd wanneer een bestaande zaak een tussentijdse statuswijziging ontvangt.

---

## Triggercondities

Het OMC activeert dit scenario wanneer een event binnenkomt met de volgende kenmerken:

| Veld | Vereiste waarde |
|---|---|
| `kanaal` | `zaken` |
| `resource` | `status` |
| `actie` | `create` |

### Voorbeeld payload

```json
{
  "actie": "create",
  "kanaal": "zaken",
  "resource": "status",
  "kenmerken": {
    "zaaktype": "https://openzaak.mijnstad.nl/catalogi/api/v1/zaaktypen/11111111-1111-1111-1111-111111111111",
    "bronorganisatie": "123456789",
    "vertrouwelijkheidaanduiding": "openbaar"
  },
  "hoofdObject": "https://openzaak.mijnstad.nl/zaken/api/v1/zaken/22222222-2222-2222-2222-222222222222",
  "resourceUrl": "https://openzaak.mijnstad.nl/zaken/api/v1/statussen/44444444-4444-4444-4444-444444444444",
  "aanmaakdatum": "2026-01-15T10:30:00Z"
}
```

> Dit payload-formaat is identiek voor alle drie zaakscenario's ([Zaak aangemaakt](zaak-aangemaakt.md), [Zaak gewijzigd](zaak-gewijzigd.md), [Zaak afgesloten](zaak-afgesloten.md)). Het OMC bepaalt welk scenario van toepassing is aan de hand van het opgehaalde statustype (`volgnummer`/`isEindstatus`), niet aan de hand van het event zelf.

---

## Sequence diagram

Het onderstaande diagram toont de volledige call flow voor alle drie zaakscenario's. Het **Zaak gewijzigd** pad wordt gevolgd wanneer `volgnummer > 1` en `isEindstatus == false`.

```mermaid
sequenceDiagram
    participant NA as NotificatieAPI
    participant OMC as OMC
    participant OZ as OpenZaak
    participant OK as OpenKlant
    participant NL as NotifyNL

    NA->>OMC: POST /api/v2/events<br/>{kanaal=zaken, resource=status, actie=create,<br/>resourceUrl, mainObjectUri}

    rect rgb(240, 248, 255)
        Note over OMC,OZ: Scenario resolution
        OMC->>OZ: GET /statussen/{uuid}
        OZ-->>OMC: {typeUri, datumStatusGezet}
        OMC->>OZ: GET /statustypen/{uuid}
        OZ-->>OMC: {volgnummer, isEindstatus, informeren}
        Note over OMC: ✓ informeren == true (anders: abort)
    end

    alt volgnummer == 1 → Zaak aangemaakt
        rect rgb(240, 255, 248)
            Note over OMC,OZ: Prepare data
            OMC->>OZ: GET /zaken/{uuid}
            OZ-->>OMC: {identificatie, omschrijving, zaaktype, ...}
            Note over OMC: ✓ zaaktype.identificatie ∈ ZGW_WHITELIST_ZAAKCREATE_IDS
            OMC->>OZ: GET /rollen/?zaak={uri}
            OZ-->>OMC: {betrokkeneIdentificatie: {inpBsn}, involvedPartyUri?}
        end

    else volgnummer > 1 AND isEindstatus == false → Zaak gewijzigd
        rect rgb(240, 255, 248)
            Note over OMC,OZ: Prepare data
            OMC->>OZ: GET /zaken/{uuid}
            OZ-->>OMC: {identificatie, omschrijving, zaaktype, ...}
            Note over OMC: ✓ zaaktype.identificatie ∈ ZGW_WHITELIST_ZAAKUPDATE_IDS
            OMC->>OZ: GET /rollen/?zaak={uri}
            OZ-->>OMC: {betrokkeneIdentificatie: {inpBsn}, involvedPartyUri?}
        end

    else isEindstatus == true → Zaak afgesloten
        rect rgb(240, 255, 248)
            Note over OMC,OZ: Prepare data
            OMC->>OZ: GET /zaken/{uuid}
            OZ-->>OMC: {identificatie, omschrijving, zaaktype, resultaat?, ...}
            Note over OMC: ✓ zaaktype.identificatie ∈ ZGW_WHITELIST_ZAAKCLOSE_IDS
            OMC->>OZ: GET /resultaattypen/{uuid} (alleen als zaak resultaat heeft)
            OZ-->>OMC: {omschrijving, toelichting}
            OMC->>OZ: GET /rollen/?zaak={uri}
            OZ-->>OMC: {betrokkeneIdentificatie: {inpBsn}, involvedPartyUri?}
        end
    end

    alt geen involvedPartyUri — gebruik BSN
        OMC->>OK: GET /klanten/?inpBsn={bsn}
    else involvedPartyUri aanwezig
        OMC->>OK: GET /partijen/{uuid}
    end
    OK-->>OMC: {voornaam, achternaam, emailadres, telefoonnummer, kanaal}

    rect rgb(253, 242, 248)
        Note over OMC,NL: Notify
        Note over OMC: Selecteer kanaal op basis van distributionChannel
        OMC->>NL: POST /v2/notifications/email (of /sms / /letter)<br/>{template_id, personalisation, reference: {caseId, partyId}}
        NL-->>OMC: {id, status: "created"}
    end

    rect rgb(255, 249, 231)
        Note over OMC,OK: Contactmoment
        OMC->>OK: POST /contactmomenten {kanaal, tekst, zaak, klant}
        OK-->>OMC: {uuid, url}
        OMC->>OK: POST /zaakcontactmomenten {zaak, contactmoment}
        OK-->>OMC: 201 Created
        OMC->>OK: POST /klantcontactmomenten {klant, contactmoment}
        OK-->>OMC: 201 Created
    end

    OMC-->>NA: HTTP 201 Created
```

---

## Verwerkingslogica

Nadat het event is ontvangen, haalt het OMC de statusgegevens op en controleert de volgende condities **in volgorde**. Als één conditie niet klopt, wordt de verwerking afgebroken.

### Stap 1 — Statustype ophalen

Het OMC haalt het statustype op via de `typeUri` van de ontvangen status.

### Stap 2 — Volgnummer check

```
statustype.volgnummer != 1
```

Het volgnummer moet groter zijn dan 1. Volgnummer 1 wordt afgehandeld door [Zaak aangemaakt](zaak-aangemaakt.md).

### Stap 3 — Eindstatus check

```
statustype.isEindstatus == false
```

Als het statustype de eindstatus is, wordt dit event afgehandeld door [Zaak afgesloten](zaak-afgesloten.md).

### Stap 4 — Informeren check

```
statustype.informeren == true
```

Het statustype in Open Zaak moet het veld `informeren` op `true` hebben staan. Als dit `false` is, verstuurt het OMC geen notificatie voor dit statustype.

### Stap 5 — Whitelist check

```
zaaktype.identificatie ∈ ZGW_WHITELIST_ZAAKUPDATE_IDS
```

Het zaaktype van de zaak moet voorkomen in de geconfigureerde whitelist. Gebruik `*` om alle zaaktypen toe te staan.

### Stap 6 — Gegevens ophalen

Het OMC haalt aanvullende gegevens op:

1. `GET /zaken/{uuid}` — zaakgegevens
2. `GET /zaaktypen/{uuid}` — zaaktype (voor whitelist check)
3. Contactgegevens van de burger via OpenKlant (BSN of KVK)

### Stap 7 — Notificatie versturen

Het OMC verstuurt de notificatie via NotifyNL met het geconfigureerde template en schrijft daarna een contactmoment terug naar OpenKlant. Het klantcontact krijgt het zaaktype als `hoofdOnderwerpType` (de URL).

---

## Vereisten samengevat

| Conditie | Waarde |
|---|---|
| `statustype.volgnummer` | Groter dan `1` |
| `statustype.isEindstatus` | `false` |
| `statustype.informeren` | `true` |
| `zaaktype.identificatie` | Moet op whitelist staan |
| Burger heeft contactgegevens | E-mail of telefoonnummer in OpenKlant |

---

## Beschikbare templateplaceholders

| Placeholder | Bron | Beschrijving |
|---|---|---|
| `((zaak.identificatie))` | zaak | Zaaknummer |
| `((zaak.omschrijving))` | zaak | Omschrijving van de zaak |
| `((status.omschrijving))` | statustype | Omschrijving van de nieuwe status |
| `((status.datumStatusGezet))` | status | Datum waarop de status is gezet |
| `((klant.voornaam))` | klant | Voornaam van de klant |
| `((klant.voorvoegselAchternaam))` | klant | Tussenvoegsel van de klant |
| `((klant.achternaam))` | klant | Achternaam van de klant |

---

## Relevante omgevingsvariabelen

| Variabele | Beschrijving |
|---|---|
| `ZGW_WHITELIST_ZAAKUPDATE_IDS` | Kommagescheiden lijst van toegestane zaaktype-identificaties, of `*` |
| `NOTIFY_TEMPLATEID_EMAIL_ZAAKUPDATE` | NotifyNL template-UUID voor e-mail |
| `NOTIFY_TEMPLATEID_SMS_ZAAKUPDATE` | NotifyNL template-UUID voor sms |
| `NOTIFY_TEMPLATEID_LETTER_ZAAKUPDATE` | NotifyNL template-UUID voor brief |
