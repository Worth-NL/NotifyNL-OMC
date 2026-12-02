// © 2024, Worth Systems.

using Common.Extensions;
using Common.Settings.Configuration;
using Common.Settings.Extensions;
using EventsHandler.Exceptions;
using EventsHandler.Properties;
using EventsHandler.Services.DataProcessing.Models.Responses;
using EventsHandler.Services.DataProcessing.Strategy.Base;
using EventsHandler.Services.DataProcessing.Strategy.Base.Interfaces;
using System.Text.Json;
using System.Text.RegularExpressions;
using WebQueries.DataQuerying.Adapter.Interfaces;
using WebQueries.DataQuerying.Models.Responses;
using WebQueries.DataQuerying.Proxy.Interfaces;
using WebQueries.DataSending.Interfaces;
using WebQueries.DataSending.Models.DTOs;
using WebQueries.DataSending.Models.Reponses;
using WebQueries.Tracing;
using ZgwModels.Extensions;
using ZgwModels.Mapping.Enums.NotificatieApi;
using ZgwModels.Mapping.Enums.Objecten;
using ZgwModels.Mapping.Enums.OpenZaak;
using ZgwModels.Mapping.Models.POCOs.NotificatieApi;
using ZgwModels.Mapping.Models.POCOs.OpenKlant;
using ZgwModels.Mapping.Models.POCOs.OpenZaak;
using ZgwModels.Mapping.Models.POCOs.OpenZaak.Decision;

namespace EventsHandler.Services.DataProcessing.Strategy.Implementations
{
    /// <summary>
    /// <inheritdoc cref="INotifyScenario"/>
    /// The strategy for "Decision made" scenario.
    /// </summary>
    /// <seealso cref="BaseScenario"/>
    internal sealed partial class DecisionMadeScenario : BaseScenario  // The keyword "partial" added to allow using [GeneratedRegex] attribute
    {
        private IQueryContext _queryContext = null!;
        private DecisionResource _decisionResource;
        private Decision _decision;
        private CaseType _caseType;
        private string _bsnNumber = string.Empty;
        private DecisionType _decisionType;
        private Case _case;

        /// <summary>
        /// Initializes a new instance of the <see cref="DecisionMadeScenario"/> class.
        /// </summary>
        public DecisionMadeScenario(
            OmcConfiguration configuration,
            IDataQueryService<NotificationEvent> dataQuery,
            INotifyService<NotifyData> notifyService)  // Dependency Injection (DI)
            : base(configuration, dataQuery, notifyService)
        {
        }

        #region Polymorphic (PrepareDataAsync)
        /// <inheritdoc cref="BaseScenario.PrepareDataAsync(NotificationEvent)"/>
        protected override async Task<PreparedData> PrepareDataAsync(NotificationEvent notification)
        {
            // Setup
            this._queryContext = this.DataQuery.From(notification);

            Guid besluitId = notification.MainObjectUri.GetGuid();
            TraceContext.Emit("besluiten", "start", $"Attempting to retrieve besluit with id {besluitId}");
            this._decisionResource = await this._queryContext.GetDecisionResourceAsync();
            TraceContext.Emit("besluiten", "ok", $"besluit with id {besluitId} retrieved");

            TraceContext.Emit("openzaak", "start", $"Attempting to retrieve informatieobject for besluit with id {besluitId}");
            InfoObject infoObject = await this._queryContext.GetInfoObjectAsync(this._decisionResource);
            TraceContext.Emit("openzaak", "ok", $"informatieobject for besluit with id {besluitId} retrieved");

            // Validation #1: The info object needs to be of a specific type
            Guid infoObjectTypeId = infoObject.TypeUri.GetGuid();
            if (!this.Configuration.ZGW.Variable.ObjectType.DecisionInfoObjectType_Uuids().Contains(infoObjectTypeId))
            {
                TraceContext.Emit("documentcheck", "abort", $"informatieobjecttype {infoObjectTypeId} is not whitelisted");
                throw new AbortedNotifyingException(
                    string.Format(ApiResources.Processing_ABORT_DoNotSendNotification_Whitelist_InfoObjectType,
                        /* {0} */ $"{infoObjectTypeId}",
                        /* {1} */ ConfigExtensions.GetVariableInfoObjectsEnvVarName()));
            }

            // Validation #2: Status needs to be definitive
            if (infoObject.Status != MessageStatus.Definitive)
            {
                TraceContext.Emit("documentcheck", "abort", $"informatieobject status is {infoObject.Status}, expected {MessageStatus.Definitive}");
                throw new AbortedNotifyingException(ApiResources.Processing_ABORT_DoNotSendNotification_DecisionStatus);
            }

            // Validation #3: Confidentiality needs to be acceptable
            if (infoObject.Confidentiality != PrivacyNotices.NonConfidential)
            {
                TraceContext.Emit("documentcheck", "abort", $"confidentiality is {infoObject.Confidentiality}, expected {PrivacyNotices.NonConfidential}");
                throw new AbortedNotifyingException(
                    string.Format(ApiResources.Processing_ABORT_DoNotSendNotification_DecisionConfidentiality,
                        infoObject.Confidentiality));
            }
            TraceContext.Emit("documentcheck", "ok",
                $"informatieobjecttype {infoObjectTypeId} whitelisted, status {MessageStatus.Definitive}, confidentiality {PrivacyNotices.NonConfidential}");

            // TODO: Will be aggregated with CaseStatusType in future
            TraceContext.Emit("besluiten", "start", $"Attempting to retrieve besluit with id {besluitId}");
            this._decision = await this._queryContext.GetDecisionAsync(this._decisionResource);
            TraceContext.Emit("besluiten", "ok", $"besluit with id {besluitId} retrieved");

            Guid decisionCaseId = this._decision.CaseUri.GetGuid();
            TraceContext.Emit("openzaak", "start", $"Attempting to retrieve zaaktype for zaak with id {decisionCaseId}");
            this._caseType = await this._queryContext.GetLastCaseTypeAsync(  // 3. Case type
                             await this._queryContext.GetCaseStatusesAsync(  // 2. Case statuses
                                   this._decision.CaseUri));                 // 1. Case URI
            TraceContext.Emit("openzaak", "ok", $"zaaktype for zaak with id {decisionCaseId} retrieved");

            // Validation #4: The case type identifier must be whitelisted
            ValidateCaseId(
                this.Configuration.ZGW.Whitelist.DecisionMade_IDs().IsAllowed,
                this._caseType.Identification, GetWhitelistEnvVarName());

            // Validation #5: The notifications must be enabled
            ValidateNotifyPermit(this._caseType.IsNotificationExpected);

            // Preparing party details
            this._bsnNumber = await GetBsnNumberAsync(decisionCaseId);

            TraceContext.Emit("besluiten", "start", $"Attempting to retrieve besluittype for besluit with id {besluitId}");
            this._decisionType = await this._queryContext.GetDecisionTypeAsync(this._decision);
            TraceContext.Emit("besluiten", "ok", $"besluittype for besluit with id {besluitId} retrieved");

            TraceContext.Emit("openzaak", "start", $"Attempting to retrieve zaak with id {decisionCaseId}");
            this._case = await this._queryContext.GetCaseAsync(this._decision.CaseUri);
            TraceContext.Emit("openzaak", "ok", $"zaak with id {decisionCaseId} retrieved");

            TraceContext.Emit("openklant", "start", $"Attempting to retrieve klant for zaak with id {decisionCaseId}");
            CommonPartyData party = await this._queryContext.GetPartyDataAsync(
                this._case.Uri,
                this._bsnNumber,
                this._case.Identification);
            TraceContext.Emit("openklant", "ok", $"klant for zaak with id {decisionCaseId} retrieved");

            return new PreparedData(party: party, caseUri: this._case.Uri);
        }

        private async Task<string> GetBsnNumberAsync(Guid caseId)
        {
            try
            {
                // No detail on this "ok" — the return value is the BSN itself, which the trace
                // log never carries (see TraceEvent's structural-only, no-PII rule).
                TraceContext.Emit("openzaak", "start", $"Attempting to retrieve BSN for zaak with id {caseId}");
                string bsn = await this._queryContext.GetBsnNumberAsync(  // 2. BSN number
                                   this._decision.CaseUri);                // 1. Case URI
                TraceContext.Emit("openzaak", "ok");
                return bsn;
            }
            catch (Exception)
            {
                // NOTE: Organization will not have BSN number — an expected, non-error outcome,
                // so no "fail" is emitted here (matches the pre-existing swallow-and-continue).
                return string.Empty;
            }
        }
        #endregion

        #region Polymorphic (Email logic: template + personalization)
        /// <inheritdoc cref="BaseScenario.GetEmailTemplateId()"/>
        protected override Guid GetEmailTemplateId()
            => this.Configuration.Notify.TemplateId.DecisionMade();  // NOTE: Decision has only one template


        /// <inheritdoc cref="BaseScenario.GetEmailPersonalization(ZgwModels.Mapping.Models.POCOs.OpenKlant.CommonPartyData)"/>
        protected override Dictionary<string, object> GetEmailPersonalization(CommonPartyData partyData)
        {
            Dictionary<string, object> personalization = [];

            personalization["klant.voornaam"] = partyData.Name;
            personalization["klant.voorvoegselAchternaam"] = partyData.SurnamePrefix;
            personalization["klant.achternaam"] = partyData.Surname;

            personalization["besluit.identificatie"] = this._decision.Identification;
            personalization["besluit.datum"] = $"{this._decision.Date.ConvertToDutchDateString()}";
            personalization["besluit.toelichting"] = this._decision.Explanation;
            personalization["besluit.bestuursorgaan"] = this._decision.GoverningBody;
            personalization["besluit.ingangsdatum"] = $"{this._decision.EffectiveDate.ConvertToDutchDateString()}";
            personalization["besluit.vervaldatum"] = $"{this._decision.ExpirationDate.ConvertToDutchDateString()}";
            personalization["besluit.vervalreden"] = this._decision.ExpirationReason;
            personalization["besluit.publicatiedatum"] = $"{this._decision.PublicationDate.ConvertToDutchDateString()}";
            personalization["besluit.verzenddatum"] = $"{this._decision.ShippingDate.ConvertToDutchDateString()}";
            personalization["besluit.uiterlijkereactiedatum"] = $"{this._decision.ResponseDate.ConvertToDutchDateString()}";

            personalization["besluittype.omschrijving"] = this._decisionType.Name;
            personalization["besluittype.omschrijvingGeneriek"] = this._decisionType.Description;
            personalization["besluittype.besluitcategorie"] = this._decisionType.Category;
            personalization["besluittype.publicatieindicatie"] = this._decisionType.PublicationIndicator;
            personalization["besluittype.publicatietekst"] = this._decisionType.PublicationText;
            personalization["besluittype.toelichting"] = this._decisionType.Explanation;

            personalization["zaak.identificatie"] = this._case.Identification;
            personalization["zaak.omschrijving"] = this._case.Name;
            personalization["zaak.registratiedatum"] = $"{this._case.RegistrationDate.ConvertToDutchDateString()}";

            personalization["zaaktype.omschrijving"] = this._caseType.Name;
            personalization["zaaktype.omschrijvingGeneriek"] = this._caseType.Description;

            return personalization;
        }
        #endregion

        #region Polymorphic (SMS logic: template + personalization)
        /// <inheritdoc cref="BaseScenario.GetSmsTemplateId()"/>
        protected override Guid GetSmsTemplateId()
            => this.Configuration.Notify.TemplateId.DecisionMade();  // NOTE: Decision has only one template

        /// <inheritdoc cref="BaseScenario.GetSmsPersonalization(ZgwModels.Mapping.Models.POCOs.OpenKlant.CommonPartyData)"/>
        protected override Dictionary<string, object> GetSmsPersonalization(CommonPartyData partyData)
        {
            return GetEmailPersonalization(partyData);  // NOTE: Both implementations are identical
        }
        #endregion

        #region Polymorphic (Letter logic: template + personalization)
        /// <inheritdoc cref="BaseScenario.GetLetterTemplateId"/>
        protected override Guid GetLetterTemplateId()
            => this.Configuration.Notify.TemplateId.DecisionMade();

        /// <inheritdoc cref="BaseScenario.GetLetterPersonalization(ZgwModels.Mapping.Models.POCOs.OpenKlant.CommonPartyData)"/>
        protected override Dictionary<string, object> GetLetterPersonalization(CommonPartyData partyData)
        {
            Dictionary<string, object> personalization = [];

            personalization["klant.voornaam"] = partyData.Name;
            personalization["klant.voorvoegselAchternaam"] = partyData.SurnamePrefix;
            personalization["klant.achternaam"] = partyData.Surname;
            personalization["klant.street"] = partyData.LetterAddress.Street;
            personalization["klant.number"] = partyData.LetterAddress.Number;
            personalization["klant.zip"] = partyData.LetterAddress.Zip;
            personalization["klant.city"] = partyData.LetterAddress.City;
            personalization["klant.country"] = partyData.LetterAddress.Country;

            personalization["besluit.identificatie"] = this._decision.Identification;
            personalization["besluit.datum"] = $"{this._decision.Date.ConvertToDutchDateString()}";
            personalization["besluit.toelichting"] = this._decision.Explanation;
            personalization["besluit.bestuursorgaan"] = this._decision.GoverningBody;
            personalization["besluit.ingangsdatum"] = $"{this._decision.EffectiveDate.ConvertToDutchDateString()}";
            personalization["besluit.vervaldatum"] = $"{this._decision.ExpirationDate.ConvertToDutchDateString()}";
            personalization["besluit.vervalreden"] = this._decision.ExpirationReason;
            personalization["besluit.publicatiedatum"] = $"{this._decision.PublicationDate.ConvertToDutchDateString()}";
            personalization["besluit.verzenddatum"] = $"{this._decision.ShippingDate.ConvertToDutchDateString()}";
            personalization["besluit.uiterlijkereactiedatum"] = $"{this._decision.ResponseDate.ConvertToDutchDateString()}";

            personalization["besluittype.omschrijving"] = this._decisionType.Name;
            personalization["besluittype.omschrijvingGeneriek"] = this._decisionType.Description;
            personalization["besluittype.besluitcategorie"] = this._decisionType.Category;
            personalization["besluittype.publicatieindicatie"] = this._decisionType.PublicationIndicator;
            personalization["besluittype.publicatietekst"] = this._decisionType.PublicationText;
            personalization["besluittype.toelichting"] = this._decisionType.Explanation;

            personalization["zaak.identificatie"] = this._case.Identification;
            personalization["zaak.omschrijving"] = this._case.Name;
            personalization["zaak.registratiedatum"] = $"{this._case.RegistrationDate.ConvertToDutchDateString()}";

            personalization["zaaktype.omschrijving"] = this._caseType.Name;
            personalization["zaaktype.omschrijvingGeneriek"] = this._caseType.Description;

            return personalization;
        }
        #endregion

        #region Polymorphic (ProcessDataAsync)
        [GeneratedRegex("\\\\r\\\\n|\\r\\n|\r\n|\\\\n\\n|\\n\\\\n|\\\\n\\\\n|\\n\\n|\n\n|\\\\n|\\n|\n|\\\\r|\r", RegexOptions.Compiled)]
        private static partial Regex NewlinesCharsRegexPattern();

        private const string LogiusNewlines = "\\r\\n";

        internal static string ReplaceWhitespaces(string originalText)
        {
            return NewlinesCharsRegexPattern().Replace(originalText, LogiusNewlines)
                                              .Replace("\t", "\\t");
        }

        /// <inheritdoc cref="BaseScenario.ProcessDataAsync(NotificationEvent, IReadOnlyCollection{NotifyData})"/>
        protected override async Task<ProcessingDataResponse> ProcessDataAsync(NotificationEvent notification, IReadOnlyCollection<NotifyData> notifyData)
        {
            if (notifyData.IsEmpty())
            {
                return ProcessingDataResponse.Failure_Empty();
            }

            NotifyTemplateResponse templateResponse =
                // NOTE: Most likely there will be only a single package of data received
                await this.NotifyService.GenerateTemplatePreviewAsync(notifyData.First());

            if (templateResponse.IsFailure)
            {
                return ProcessingDataResponse.Failure(templateResponse.Error);
            }

            // Adjusting the body for Logius system
            string modifiedResponseBody = ReplaceWhitespaces(templateResponse.Body);

            // Prepare HTTP Request Body
            this._queryContext = this.DataQuery.From(notification);

            string commaSeparatedUris = await GetValidInfoObjectUrisAsync(this._queryContext);
            if (commaSeparatedUris.IsNullOrEmpty())
            {
                return ProcessingDataResponse.Failure(ApiResources.Processing_ERROR_Scenario_MissingInfoObjectsURIs);
            }

            string dataJson = PrepareDataJson(templateResponse.Subject, modifiedResponseBody, commaSeparatedUris);

            // Decision Made never actually sends via Notify NL — the preview above is as far as
            // that goes. This POST to Objecten (for the citizen portal to read) is its real
            // "output" step, standing in for a channel send.
            Guid processBesluitId = this._decisionResource.DecisionUri.GetGuid();
            Guid objectUuid = GetObjectUuid(notification);

            TraceContext.Emit("objecten", "start", $"Attempting to create object {objectUuid} for besluit with id {processBesluitId}");
            HttpRequestResponse requestResponse = await this._queryContext.CreateObjectAsync(
                                                        this._queryContext.PrepareObjectJsonBody(dataJson, objectUuid));

            if (requestResponse.IsFailure)
            {
                // A redelivery of this notification finds the object of an earlier delivery. Open Objecten refuses the
                // second create (a 400 from 4.0.0 on, a 500 before that, and also a 500 when two deliveries arrive at the
                // same moment), so whether the object exists is looked up instead of being read from the error
                if (await this._queryContext.ObjectExistsAsync(objectUuid))
                {
                    TraceContext.Emit("objecten", "ok", $"object {objectUuid} for besluit with id {processBesluitId} already exists; not created again");

                    return ProcessingDataResponse.Success(isSent: false);
                }

                TraceContext.Emit("objecten", "fail", requestResponse.JsonResponse);

                return ProcessingDataResponse.Failure(requestResponse.JsonResponse);
            }

            WarnWhenUuidIgnored(requestResponse.JsonResponse, objectUuid);
            TraceContext.Emit("objecten", "ok", $"object {objectUuid} for besluit with id {processBesluitId} created");

            return ProcessingDataResponse.Success(isSent: true);
        }

        /// <summary>
        /// The namespace of the UUIDs of the message objects het OMC creates for a decision.
        /// </summary>
        /// <remarks>
        ///   UUID version 5 of "https://github.com/Worth-NL/NotifyNL-OMC/objects/decision-message" in the URL namespace.
        /// </remarks>
        private static readonly Guid s_decisionMessageNamespace = new("002ecb34-986e-52ef-82c1-351b80a13c47");

        /// <summary>
        /// Gets the UUID of the message object for this notification: the same on every delivery of it.
        /// </summary>
        /// <remarks>
        ///   Based on the "besluitinformatieobject" the notification is about, so every document linked to a decision still
        ///   gets its own message. No personal data goes into it: the name could be found back from the UUID.
        /// </remarks>
        internal static Guid GetObjectUuid(NotificationEvent notification)
            => s_decisionMessageNamespace.CreateNameBased(notification.ResourceUri.AbsoluteUri);

        /// <summary>
        /// Warns when Open Objecten gave the created object a different UUID than het OMC asked for: a redelivery of the
        /// notification then creates another message object, as no second create is refused.
        /// </summary>
        private static void WarnWhenUuidIgnored(string createdObjectJson, Guid expectedUuid)
        {
            Guid? actualUuid = null;

            try
            {
                using JsonDocument document = JsonDocument.Parse(createdObjectJson);

                if (document.RootElement.TryGetProperty("uuid", out JsonElement uuidElement) &&
                    uuidElement.TryGetGuid(out Guid uuid))
                {
                    actualUuid = uuid;
                }
            }
            catch (JsonException)
            {
                // NOTE: Not a reason to fail the notification: the object was created
            }

            if (actualUuid == expectedUuid)
            {
                return;
            }

            string message = $"Open Objecten created the message object with UUID {actualUuid?.ToString() ?? "(unknown)"} " +
                             $"instead of {expectedUuid}; a redelivery of this notification will create another message object. " +
                             "Use Open Objecten 4.0.0 or later.";

            TraceContext.Emit("objecten", "ok", message);
            SentrySdk.CaptureMessage(message, SentryLevel.Warning);
        }

        /// <summary>
        /// Gets references in <see cref="Uri"/> format to <see cref="ZgwModels.Mapping.Models.POCOs.OpenZaak.Decision.InfoObject"/>s meeting certain criteria.
        /// </summary>
        /// <returns>
        ///   The comma-separated absolute <see cref="Uri"/> references to valid <see cref="ZgwModels.Mapping.Models.POCOs.OpenZaak.Decision.InfoObject"/>s in the given format:
        ///   <code>
        ///     ""absoluteUri", "absoluteUri", "absoluteUri""
        ///   </code>
        /// </returns>
        /// <exception cref="ArgumentException"/>
        /// <exception cref="HttpRequestException"/>
        /// <exception cref="JsonException"/>
        private async Task<string> GetValidInfoObjectUrisAsync(IQueryContext queryContext)
        {
            Guid besluitId = this._decisionResource.DecisionUri.GetGuid();

            // Retrieve documents
            TraceContext.Emit("besluiten", "start", $"Attempting to retrieve documenten for besluit with id {besluitId}");
            List<Document> documents = (await queryContext.GetDocumentsAsync(this._decisionResource))
                                       .Results;
            TraceContext.Emit("besluiten", "ok", $"{documents.Count} document(en) for besluit with id {besluitId} retrieved");

            // Prepare URIs
            List<string> validInfoObjectsUris = new(documents.Count);

            TraceContext.Emit("openzaak", "start", $"Attempting to retrieve informatieobjecten for {documents.Count} document(en)");
            foreach (Document document in documents)
            {
                // Retrieve info objects from documents
                InfoObject infoObject = await queryContext.GetInfoObjectAsync(document);

                // Filter out info objects not meeting the specified criteria
                if (infoObject.Confidentiality != PrivacyNotices.NonConfidential &&
                    infoObject.Status          != MessageStatus.Definitive)
                {
                    continue;
                }

                // Keep the URI references to the valid info objects
                validInfoObjectsUris.Add($"\"{document.InfoObjectUri}\"");
            }
            TraceContext.Emit("openzaak", "ok", $"{validInfoObjectsUris.Count} of {documents.Count} informatieobject(en) valid");

            return validInfoObjectsUris.Join();
        }

        /// <summary>
        ///   Prepares a block of code (responsible for message object creation) to be sent together with final JSON payload.
        /// </summary>
        /// <exception cref="KeyNotFoundException"/>
        private string PrepareDataJson(string subject, string body, string commaSeparatedUris)
        {
            const string missing = "-";

            string identificationType = (this._bsnNumber.IsNullOrEmpty() ? IdTypes.Unknown : IdTypes.Bsn).GetEnumName();  // TODO: Which type should be used for organization?
            string identificationValue = this._bsnNumber.IsNullOrEmpty() ? missing : this._bsnNumber;                     // TODO: Which value should be used for organization?

            return $"\"onderwerp\":\"{(subject.IsNullOrEmpty() ? missing : subject)}\"," +
                   $"\"berichtTekst\":\"{(body.IsNullOrEmpty() ? missing : body)}\"," +
                   $"\"publicatiedatum\":\"{this._decision.PublicationDate.ConvertToDutchDateString()}\"," +
                   $"\"referentie\":\"{this._decisionResource.DecisionUri}\"," +
                   $"\"handelingsperspectief\":\"informatie verstrekken\"," + 
                   $"\"geopend\":false," +
                   $"\"berichtType\":\"notificatie\"," + 
                   $"\"identificatie\":{{" +
                     $"\"type\":\"{identificationType}\"," +
                     $"\"value\":\"{identificationValue}\"" +
                   $"}}," +
                   $"\"bijlages\":[{commaSeparatedUris}]";
        }
        #endregion

        #region Polymorphic (GetWhitelistEnvVarName)
        /// <inheritdoc cref="BaseScenario.GetWhitelistEnvVarName()"/>
        protected override string GetWhitelistEnvVarName() => this.Configuration.ZGW.Whitelist.DecisionMade_IDs().ToString();
        #endregion
    }
}