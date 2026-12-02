# BRP / Haal Centraal

Het OMC kan optioneel integreren met de BRP (Basisregistratie Personen) via de Haal Centraal BRP Personen API (v2.0). Het OMC gebruikt BRP uitsluitend voor het postadres van de brief-terugval in het [Berichtenbox/MOBB-scenario](../werkwijzen/scenarios/berichtenbox-mobb.md#brief). Alle andere scenario's halen naam- en contactgegevens uit OpenKlant.

---

## Opgehaalde BRP-gegevens

Het OMC raadpleegt BRP met het BSN van de ontvanger (`POST {BRP_BASEURL}/brp/personen`, type `RaadpleegMetBurgerservicenummer`) en vraagt de velden `burgerservicenummer`, `naam`, `adressering` en `geslacht` op. Het autorisatieprofiel bij de BRP-aanbieder moet deze velden op BSN toestaan.

Uit het antwoord gebruikt het OMC:

| BRP-gegeven | Brief-personalisatie |
|---|---|
| `adressering.aanschrijfwijze.naam` (of `aanhef`/`gebruikInLopendeTekst` als terugval) | `address_line_1` |
| `adressering.adresregel1` | `address_line_2` |
| `adressering.adresregel2` | `address_line_3` |
| `adressering.adresregel3` (alleen als BRP deze levert) | `address_line_4` |
| `adressering.land.omschrijving` (alleen als BRP deze levert) | `address_line_4` óf `address_line_5` |

> BRP wordt pas aangeroepen als de brief-terugval daadwerkelijk bereikt wordt. Levert BRP geen `adresregel1`, dan kan er geen brief verstuurd worden en stopt de keten.

---

## Endpoint

| Variabele | Beschrijving |
|---|---|
| `BRP_BASEURL` | Basis-URL van de BRP / WS Gateway-dienst — vereist wanneer de BRP-integratie gebruikt wordt |

## Testadres in plaats van BRP

In een testomgeving zonder BRP-koppeling kan de Berichtenbox-brief toch verstuurd worden: zet `BRP_GEBRUIK_TESTADRES` op `true` (standaard `false`). Het OMC roept BRP dan niet aan en gebruikt het adres van Worth Systems ("Worth Systems t.a.v. OMC-test", Laan van Vredenoord 11, 2289 DA Rijswijk), zodat de brief tot en met de (test)printstraat gaat. Bij het opstarten en bij elke brief komt er een waarschuwing in de log, en het dashboard toont het als niet ok. Wordt geweigerd in productie: staat `ASPNETCORE_ENVIRONMENT` op `Production` of is hij niet gezet, dan start het OMC niet (en gaat er geen brief naar het testadres). Zet in een testomgeving dus bijvoorbeeld `ASPNETCORE_ENVIRONMENT=Test`.

---

## Tweelaagse beveiliging

De BRP-verbinding vereist twee beveiligingslagen:

### Laag 1 — Keycloak OAuth2-tokenuitwisseling

Het OMC haalt eerst met `client_credentials` een service-token op bij Keycloak en wisselt dat vervolgens in voor een token dat geldig is voor de BRP-audience (`urn:ietf:params:oauth:grant-type:token-exchange`).

| Variabele | Beschrijving |
|---|---|
| `KEYCLOAK_AUTHSERVERURL` | Basis-URL van de Keycloak-autorisatieserver — het OMC voegt hier zelf `/token` aan toe |
| `KEYCLOAK_CLIENTID` | OAuth2 client ID geregistreerd in Keycloak |
| `KEYCLOAK_CLIENTSECRET` | OAuth2 clientgeheim |
| `KEYCLOAK_TOKENEXCHANGEAUDIENCE` | Doelgroep (audience) van het uitgewisselde token (standaard: `haalcentraal`) |

### Laag 2 — Mutuele TLS (mTLS)

De BRP API vereist dat het OMC een clientcertificaat presenteert bij elke aanroep. De private key moet een RSA-key zijn.

| Variabele | Beschrijving |
|---|---|
| `BRP_CLIENTCERT_PEM_PATH` | Bestandspad naar het PEM-gecodeerde clientcertificaat |
| `BRP_CLIENTKEY_PEM_PATH` | Bestandspad naar de PEM-gecodeerde private key |

> Dit zijn **bestandspaden**, geen base64-blobs: het OMC leest beide bestanden van schijf en combineert ze met `X509Certificate2.CreateFromPem`. Ontbreken de variabelen of de bestanden, dan start het OMC gewoon op — maar zijn BRP-aanroepen niet beschikbaar.

Zie [Omgevingsvariabelen](../configuratie/omgevingsvariabelen.md) voor de volledige lijst.

---

## Operationele notities

- BRP-gegevens worden uitsluitend in het geheugen verwerkt — nooit opgeslagen of gelogd
- Als BRP niet beschikbaar is of geen bruikbaar adres levert, wordt de MOBB-brief niet verstuurd — er is geen terugval op OpenKlant; het contactmoment krijgt `verdereActieOndernomen: false` en vraagt om handmatige opvolging
- Met `BERICHTENBOX_BRIEF_ZONDER_OPLEGBRIEF` aan roept het OMC BRP niet aan voor een bericht met bijlagen: de brief is dan de bijlage zelf en NotifyNL leest het adres uit het adresvenster van de PDF. Het OMC kan dan niet garanderen dat de brief op het juiste adres aankomt; zie de waarschuwing in [Omgevingsvariabelen](../configuratie/omgevingsvariabelen.md)
- Clientcertificaten moeten periodiek worden geroteerd conform de vereisten van de BRP-aanbieder
- Neem contact op met de BRP-aanbieder (RvIG of gemeente) voor certificaatuitgifte en Keycloak-registratie
