# Zaak afgesloten

Dit scenario wordt geactiveerd wanneer een zaak de eindstatus bereikt.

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
  "resourceUrl": "https://openzaak.mijnstad.nl/zaken/api/v1/statussen/55555555-5555-5555-5555-555555555555",
  "aanmaakdatum": "2026-01-15T10:30:00Z"
}
```

> Dit payload-formaat is identiek voor alle drie zaakscenario's ([Zaak aangemaakt](zaak-aangemaakt.md), [Zaak gewijzigd](zaak-gewijzigd.md), [Zaak afgesloten](zaak-afgesloten.md)). Het OMC bepaalt welk scenario van toepassing is aan de hand van het opgehaalde statustype (`volgnummer`/`isEindstatus`), niet aan de hand van het event zelf.

---

## Sequence diagram

Het onderstaande diagram toont de volledige call flow voor alle drie zaakscenario's. Het **Zaak afgesloten** pad wordt gevolgd wanneer `isEindstatus == true`.

```mermaid
sequenceDiagram
    participant NA as NotificatieAPI
    participant OMC as OMC
    participant OZ as OpenZaak
    participant OK as OpenKlant
    participant NL as NotifyNL

    NA->>OMC: POST /Events/Listen<br/>{kanaal=zaken, resource=status, actie=create,<br/>resourceUrl, hoofdObject}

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

    alt geen involvedPartyUri — zoek op BSN
        OMC->>OK: GET /partijen?partijIdentificator__codeSoortObjectId=bsn<br/>&partijIdentificator__objectId={bsn}&expand=digitaleAdressen
    else involvedPartyUri aanwezig
        OMC->>OK: GET /partijen/{uuid}?expand=digitaleAdressen
    end
    OK-->>OMC: {partij, digitaleAdressen (e-mail, telefoon), voorkeurskanaal}

    rect rgb(253, 242, 248)
        Note over OMC,NL: Notify
        Note over OMC: Selecteer kanaal op basis van het voorkeurskanaal (distributionChannel)
        OMC->>NL: GET /v2/notifications?reference={reference}&template_type={email, sms of letter}
        NL-->>OMC: {notifications}
        alt al eerder verstuurd (herlevering)
            Note over OMC: Niet opnieuw versturen
            OMC-->>NA: HTTP 202 Accepted
        else nog niet verstuurd
            OMC->>NL: POST /v2/notifications/email (of /sms / /letter)<br/>{template_id, personalisation, reference: {zaak, partij}}
            NL-->>OMC: 201 Created {id}
            OMC-->>NA: HTTP 201 Created
        end
    end

    Note over NL: NotifyNL bezorgt de notificatie (asynchroon)

    rect rgb(255, 249, 231)
        Note over NL,OK: Afleverstatus en klantcontact
        NL->>OMC: POST /Notify/Confirm<br/>{id, reference, status}
        Note over OMC: Tussentijdse status: niets registreren, HTTP 202
        OMC->>NL: GET /v2/notifications/{id}
        NL-->>OMC: {subject, body, sent_at}
        OMC->>OK: GET /klantcontacten?hadBetrokkene__wasPartij__uuid={partij}<br/>&onderwerpobject__onderwerpobjectidentificatorObjectId={zaak}&kanaal={kanaal}
        OK-->>OMC: {results}
        alt nog geen klantcontact met dit NotifyNL-notificatie-id
            OMC->>OK: POST /maak-klantcontact<br/>{klantcontact, betrokkene (partij), onderwerpobject (zaak)}
            OK-->>OMC: 201 Created
        end
        OMC->>OK: POST /actorklantcontacten {actor (OMC), klantcontact}
        OK-->>OMC: 201 Created
        OMC-->>NL: HTTP 201 Created (bij een fout: 500, NotifyNL probeert opnieuw)
    end
```

---

## Verwerkingslogica

Nadat het event is ontvangen, haalt het OMC de statusgegevens op en controleert de volgende condities **in volgorde**. Als één conditie niet klopt, wordt de verwerking afgebroken.

### Stap 1 — Statustype ophalen

Het OMC haalt het statustype op via de `typeUri` van de ontvangen status.

### Stap 2 — Eindstatus check

```
statustype.isEindstatus == true
```

Alleen statustypes gemarkeerd als eindstatus activeren dit scenario. Tussentijdse statussen worden afgehandeld door [Zaak aangemaakt](zaak-aangemaakt.md) of [Zaak gewijzigd](zaak-gewijzigd.md).

### Stap 3 — Informeren check

```
statustype.informeren == true
```

Het statustype in Open Zaak moet het veld `informeren` op `true` hebben staan. Als dit `false` is, verstuurt het OMC geen notificatie voor dit statustype.

### Stap 4 — Whitelist check

```
zaaktype.identificatie ∈ ZGW_WHITELIST_ZAAKCLOSE_IDS
```

Het zaaktype van de zaak moet voorkomen in de geconfigureerde whitelist. Gebruik `*` om alle zaaktypen toe te staan.

### Stap 5 — Gegevens ophalen

Het OMC haalt aanvullende gegevens op:

1. `GET /zaken/{uuid}` — zaakgegevens
2. `GET /zaaktypen/{uuid}` — zaaktype (voor whitelist check)
3. `GET /resultaattypen/{uuid}` — resultaattype (optioneel, alleen als de zaak een resultaat heeft)
4. Contactgegevens van de burger via OpenKlant (BSN of KVK)

### Stap 6 — Notificatie versturen

Het OMC verstuurt de notificatie via NotifyNL met het geconfigureerde template en antwoordt Open Notificaties met `201 Created` (of `202 Accepted` als de notificatie al eerder verstuurd was). Het klantcontact schrijft het OMC pas in OpenKlant als NotifyNL de afleverstatus terugmeldt via `/Notify/Confirm`, zowel bij een afgeleverde als bij een mislukte notificatie. Het klantcontact krijgt het zaaktype als `hoofdOnderwerpType` (de URL).

---

## Vereisten samengevat

| Conditie | Waarde |
|---|---|
| `statustype.isEindstatus` | `true` |
| `statustype.informeren` | `true` |
| `zaaktype.identificatie` | Moet op whitelist staan |
| Burger heeft contactgegevens | E-mail of telefoonnummer in OpenKlant |

---

## Beschikbare templateplaceholders

| Placeholder | Bron | Beschrijving |
|---|---|---|
| `((zaak.identificatie))` | zaak | Zaaknummer |
| `((zaak.omschrijving))` | zaak | Omschrijving van de zaak |
| `((zaak.einddatum))` | zaak | Einddatum van de zaak |
| `((status.omschrijving))` | statustype | Omschrijving van de eindstatus |
| `((zaak.resultaat.resultaatType.omschrijving))` | resultaattype | Interne omschrijving van het resultaat (leeg zonder resultaat) |
| `((zaak.resultaat.resultaatType.omschrijvingGeneriek))` | resultaattype | Generieke, voor de burger leesbare omschrijving van het resultaat, zoals MijnDenHaag die toont (leeg zonder resultaat, of als de Catalogi API hem niet levert) |
| `((klant.voornaam))` | klant | Voornaam van de klant |
| `((klant.voorvoegselAchternaam))` | klant | Tussenvoegsel van de klant |
| `((klant.achternaam))` | klant | Achternaam van de klant |

---

## Relevante omgevingsvariabelen

| Variabele | Beschrijving |
|---|---|
| `ZGW_WHITELIST_ZAAKCLOSE_IDS` | Kommagescheiden lijst van toegestane zaaktype-identificaties, of `*` |
| `NOTIFY_TEMPLATEID_EMAIL_ZAAKCLOSE` | NotifyNL template-UUID voor e-mail |
| `NOTIFY_TEMPLATEID_SMS_ZAAKCLOSE` | NotifyNL template-UUID voor sms |
| `NOTIFY_TEMPLATEID_LETTER_ZAAKCLOSE` | NotifyNL template-UUID voor brief |
