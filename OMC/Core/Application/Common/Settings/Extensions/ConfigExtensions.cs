// © 2023, Worth Systems.

using Common.Constants;
using Common.Properties;
using Common.Settings.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Common.Settings.Extensions
{
    /// <summary>
    /// Extension methods for <see cref="IConfiguration"/> used in other projects.
    /// where the <see cref="OmcConfiguration"/> service is not existing yet so, it could
    /// not be retrieved from <see cref="IServiceCollection"/>.
    /// </summary>
    public static class ConfigExtensions
    {
        #region Environment variable names
        private static readonly object s_padlock = new();

        /// <summary>
        /// The "ASPNETCORE_ENVIRONMENT" environment variable.
        /// </summary>
        public static string AspNetCoreEnvironment => "ASPNETCORE_ENVIRONMENT";

        /// <summary>
        /// The "SENTRY_DSN" environment variable.
        /// </summary>
        public static string SentryDsn => "SENTRY_DSN";

        /// <summary>
        /// The Keycloak authentication server base URL environment variable ("KEYCLOAK_AUTHSERVERURL").
        /// </summary>
        public static string KeyCloakAuthServerUrl => "KEYCLOAK_AUTHSERVERURL";

        /// <summary>
        /// The Keycloak client identifier environment variable ("KEYCLOAK_CLIENTID").
        /// </summary>
        public static string KeyCloakClientId => "KEYCLOAK_CLIENTID";

        /// <summary>
        /// The Keycloak client secret environment variable ("KEYCLOAK_CLIENTSECRET").
        /// </summary>
        public static string KeyCloakClientSecret => "KEYCLOAK_CLIENTSECRET";

        /// <summary>
        /// The Keycloak token exchange audience environment variable ("KEYCLOAK_TOKENEXCHANGEAUDIENCE").
        /// </summary>
        public static string KeyCloakTokenExchangeAudience => "KEYCLOAK_TOKENEXCHANGEAUDIENCE";

        /// <summary>
        /// The base URL for the BRP service, provided via the "BRP_BASEURL" environment variable.
        /// </summary>
        public static string BrpBaseUrl => "BRP_BASEURL";

        /// <summary>
        /// The certificate for the BRP service, provided via the "BRP_CLIENTCERT_PEM_PATH" environment variable.
        /// </summary>
        public static string BrpCertificatePem => "BRP_CLIENTCERT_PEM_PATH";

        /// <summary>
        /// The certificate key for the BRP service, provided via the ""BRP_CLIENTKEY_PEM_PATH" environment variable.
        /// </summary>
        public static string BrpCertificateKey => "BRP_CLIENTKEY_PEM_PATH";

        /// <summary>
        /// Uses a fixed test address instead of BRP for the Berichtenbox letter, provided via the
        /// "BRP_GEBRUIK_TESTADRES" environment variable.
        /// </summary>
        /// <remarks>
        ///   Off unless set to "true" (or "1"). For test environments without a BRP connection: BRP is then not
        ///   called and every letter goes to the Worth Systems address, so the letter flow can be tested end to
        ///   end against a (test) printstraat. Refused in production (see <see cref="IsProductionEnvironment"/>): het OMC
        ///   does not start, and no letter goes to the test address.
        /// </remarks>
        public static string BrpUseTestAddress => "BRP_GEBRUIK_TESTADRES";

        /// <summary>
        /// Whether <see cref="BrpUseTestAddress"/> is switched on for this environment.
        /// </summary>
        public static bool IsBrpTestAddressEnabled()
            => IsSwitchedOn(Environment.GetEnvironmentVariable(BrpUseTestAddress));

        /// <summary>
        /// Sends the Berichtenbox letter without an oplegbrief, provided via the "BERICHTENBOX_BRIEF_ZONDER_OPLEGBRIEF"
        /// environment variable (#273).
        /// </summary>
        /// <remarks>
        ///   Off unless set to "true" (or "1"). When on, a letter for a Bericht with attachments is its attachment PDF
        ///   itself ("Notify NL" merges two into one), sent as a precompiled letter instead of through the
        ///   "NOTIFY_TEMPLATEID_LETTER_MESSAGEBOX" template. BRP is then not called: "Notify NL" reads the address from
        ///   the address window of the PDF, so het OMC cannot guarantee the letter reaches the right address. A Bericht
        ///   without attachments gets no letter at all: a failed klantcontact says why, for manual follow-up.
        /// </remarks>
        public static string MessageBoxLetterWithoutCoverLetter => "BERICHTENBOX_BRIEF_ZONDER_OPLEGBRIEF";

        /// <summary>
        /// Whether <see cref="MessageBoxLetterWithoutCoverLetter"/> is switched on for this environment.
        /// </summary>
        public static bool IsMessageBoxLetterWithoutCoverLetterEnabled()
            => IsSwitchedOn(Environment.GetEnvironmentVariable(MessageBoxLetterWithoutCoverLetter));

        /// <summary>
        /// Whether this OMC runs in production, according to <see cref="AspNetCoreEnvironment"/>.
        /// </summary>
        /// <remarks>
        ///   "Production" (case-insensitive) or unset is production: ASP.NET Core itself runs as "Production" when the
        ///   variable is not set. A test environment that uses <see cref="BrpUseTestAddress"/> has to set another value,
        ///   e.g. "Test".
        /// </remarks>
        public static bool IsProductionEnvironment()
        {
            string? environment = Environment.GetEnvironmentVariable(AspNetCoreEnvironment);

            return string.IsNullOrWhiteSpace(environment) ||
                   environment.Trim().Equals("Production", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// The "MIJNOVERHEID_WEBHOOK_URL" environment variable.
        /// </summary>
        public static string MijnOverheidWebHookUrl => "MIJNOVERHEID_WEBHOOK_URL";

        /// <summary>
        /// The OAuth2 client ID for MijnOverheid, provided via the "MIJNOVERHEID_AUTH_CLIENTID" environment variable.
        /// </summary>
        public static string MijnOverheidClientId => "MIJNOVERHEID_AUTH_CLIENTID";

        /// <summary>
        /// The OAuth2 client secret for MijnOverheid, provided via the "MIJNOVERHEID_AUTH_SECRET" environment variable.
        /// </summary>
        public static string MijnOverheidSecret => "MIJNOVERHEID_AUTH_SECRET";

        /// <summary>
        /// The OAuth2 token endpoint for MijnOverheid, provided via the "MIJNOVERHEID_AUTH_TOKEN_ENDPOINT" environment variable.
        /// </summary>
        public static string MijnOverheidTokenEndpoint => "MIJNOVERHEID_AUTH_TOKEN_ENDPOINT";

        // TODO: Most of these environment variable names can be objectified in OmcConfiguration
        /// <summary>
        /// The "SENTRY_ENVIRONMENT" environment variable.
        /// </summary>
        public static string SentryEnvironment => "SENTRY_ENVIRONMENT";

        /// <summary>
        /// Comma-separated list of allowed CORS origins for the standalone dashboard frontend,
        /// provided via the "DASHBOARD_ORIGINS" environment variable.
        /// </summary>
        public static string DashboardOrigins => "DASHBOARD_ORIGINS";

        /// <summary>
        /// The URL of the standalone dashboard frontend that the OMC root path redirects to,
        /// provided via the "DASHBOARD_URL" environment variable.
        /// </summary>
        public static string DashboardUrl => "DASHBOARD_URL";

        /// <summary>
        /// Switches the status dashboard on, provided via the "DASHBOARD_ENABLED" environment variable.
        /// </summary>
        /// <remarks>
        ///   Off unless set to "true" (or "1"). The dashboard pages and their APIs, including the live
        ///   trace stream, are served without authentication, so an environment only exposes them when
        ///   it asks to — a new or forgotten deployment stays closed.
        /// </remarks>
        public static string DashboardEnabled => "DASHBOARD_ENABLED";

        /// <summary>
        /// Whether <see cref="DashboardEnabled"/> is switched on for this environment.
        /// </summary>
        public static bool IsDashboardEnabled()
            => IsSwitchedOn(Environment.GetEnvironmentVariable(DashboardEnabled));

        /// <summary>
        /// Reads an on/off environment value: "true" or "1" (case-insensitive, surrounding spaces
        /// ignored) is on, anything else — including unset — is off.
        /// </summary>
        public static bool IsSwitchedOn(string? value)
        {
            string trimmed = value?.Trim() ?? string.Empty;

            return trimmed.Equals("true", StringComparison.OrdinalIgnoreCase) || trimmed == "1";
        }

        private static string? s_openZaakDomainEnvVarName;

        private static string? s_ktoUrlValue;

        /// <summary>
        /// Gets the KTO API URL.
        /// </summary>
        public static string KtoUrl(OmcConfiguration? configuration = null)
        {
            if (configuration != null)
            {
                return configuration.KTO.Url();
            }

            if (s_ktoUrlValue != null)
            {
                return s_ktoUrlValue;
            }

            string? urlFromEnv = Environment.GetEnvironmentVariable("KTO_URL");
            s_ktoUrlValue = urlFromEnv ?? "https://default-kto-url.com";

            return s_ktoUrlValue;
        }

        private static string GetEndpointOpenZaakEnvVarName()
        {
            lock (s_padlock)
            {
                return s_openZaakDomainEnvVarName ??= ($"{nameof(OmcConfiguration.ZGW)}_" +
                                                       $"{nameof(OmcConfiguration.ZGW.Endpoint)}_" +
                                                       $"{nameof(OmcConfiguration.ZGW.Endpoint.OpenZaak)}")
                                                      .ToUpper();
            }
        }

        private static string? s_openKlantDomainEnvVarName;

        private static string GetEndpointOpenKlantEnvVarName()
        {
            lock (s_padlock)
            {
                return s_openKlantDomainEnvVarName ??= ($"{nameof(OmcConfiguration.ZGW)}_" +
                                                        $"{nameof(OmcConfiguration.ZGW.Endpoint)}_" +
                                                        $"{nameof(OmcConfiguration.ZGW.Endpoint.OpenKlant)}")
                                                       .ToUpper();
            }
        }

        private static string? s_messageAllowedEnvVarName;

        /// <summary>
        /// The "ZGW_WHITELIST_MESSAGEALLOWED" environment variable.
        /// </summary>
        public static string GetWhitelistMessageAllowedEnvVarName()
        {
            lock (s_padlock)
            {
                return s_messageAllowedEnvVarName ??= ($"{nameof(OmcConfiguration.ZGW)}_" +
                                                       $"{nameof(OmcConfiguration.ZGW.Whitelist)}_" +
                                                       $"{nameof(OmcConfiguration.ZGW.Whitelist.Message_Allowed)}")
                                                      .ToUpper();
            }
        }

        private static string? s_printAllowedEnvVarName;

        /// <summary>
        /// The "ZGW_WHITELIST_PRINTALLOWED" environment variable.
        /// </summary>
        public static string GetWhitelistPrintAllowedEnvVarName()
        {
            lock (s_padlock)
            {
                return s_printAllowedEnvVarName ??= ($"{nameof(OmcConfiguration.ZGW)}_" +
                                                     $"{nameof(OmcConfiguration.ZGW.Whitelist)}_" +
                                                     $"{nameof(OmcConfiguration.ZGW.Whitelist.Print_Allowed)}")
                                                    .ToUpper();
            }
        }

        private static string? s_genObjectTypeEnvVarName;

        /// <summary>
        /// The "ZGW_VARIABLE_OBJECTTYPE_..._OBJECTTYPE_UUID" environment variable.
        /// </summary>
        public static string GetGenericVariableObjectTypeEnvVarName()
        {
            lock (s_padlock)
            {
                return s_genObjectTypeEnvVarName ??= ($"{nameof(OmcConfiguration.ZGW)}_" +
                                                      $"{nameof(OmcConfiguration.ZGW.Variable)}_" +
                                                      $"{nameof(OmcConfiguration.ZGW.Variable.ObjectType)}_" +
                                                      $"...OBJECTTYPE_UUID")
                                                     .ToUpper();
            }
        }

        private static string? s_infoObjectTypesEnvVarName;

        /// <summary>
        /// The "ZGW_VARIABLE_OBJECTTYPE_DECISIONINFOOBJECTTYPE_UUIDS" environment variable.
        /// </summary>
        public static string GetVariableInfoObjectsEnvVarName()
        {
            lock (s_padlock)
            {
                return s_infoObjectTypesEnvVarName ??= ($"{nameof(OmcConfiguration.ZGW)}_" +
                                                        $"{nameof(OmcConfiguration.ZGW.Variable)}_" +
                                                        $"{nameof(OmcConfiguration.ZGW.Variable.ObjectType)}_" +
                                                        $"{nameof(OmcConfiguration.ZGW.Variable.ObjectType.DecisionInfoObjectType_Uuids)}")
                                                       .ToUpper();
            }
        }
        #endregion

        #region GetValue<T>
        /// <summary>
        /// Gets type of encryption used in the application for JWT tokens.
        /// </summary>
        /// <param name="configuration">The application configuration.</param>
        public static bool IsEncryptionAsymmetric(this IConfiguration configuration)
        {
            const string key = $"{nameof(OmcConfiguration.AppSettings.Encryption)}:" +
                               $"{nameof(OmcConfiguration.AppSettings.Encryption.IsAsymmetric)}";

            return configuration.GetValue<bool>(key);
        }

        private static string? s_openZaakDomainValue;

        /// <summary>
        /// Gets the OpenZaak domain.
        /// </summary>
        public static string OpenZaakDomain(OmcConfiguration? configuration = null)
        {
            // Case #1: Instance usage
            if (configuration != null)
            {
                return configuration.ZGW.Endpoint.OpenZaak();
            }

            // Case #2: Static usage
            return s_openZaakDomainValue ??=
                Environment.GetEnvironmentVariable(GetEndpointOpenZaakEnvVarName()) ?? "https:/";
        }

        private static string? s_openKlantDomainValue;

        /// <summary>
        /// Gets the OpenKlant domain.
        /// </summary>
        public static string OpenKlantDomain(OmcConfiguration? configuration = null)
        {
            // Case #1: Instance usage
            if (configuration != null)
            {
                return configuration.ZGW.Endpoint.OpenKlant();
            }

            // Case #2: Static usage
            return s_openKlantDomainValue ??=
                Environment.GetEnvironmentVariable(GetEndpointOpenKlantEnvVarName()) ?? "https:/";
        }
        #endregion

        #region Validation
        /// <summary>
        /// Gets the <see langword="string"/> value from the configuration.
        /// </summary>
        /// <exception cref="ArgumentException"/>
        public static T GetNotEmpty<T>(this T? value, string key)
        {
            return value switch
            {
                string stringValue => string.IsNullOrWhiteSpace(stringValue)
                    ? ThrowArgumentException<T>(CommonResources.Configuration_ERROR_ValueNotFoundOrEmpty, key)
                    : value,

                _ => value ??  // Valid value
                     ThrowArgumentException<T>(CommonResources.Configuration_ERROR_ValueNotFoundOrEmpty, key)
            };
        }

        /// <summary>
        /// Ensures that the value from the configuration file does not contain "http" or "https" protocol.
        /// </summary>
        /// <exception cref="ArgumentException"/>
        public static string GetWithoutProtocol(this string value)
        {
            return !value.StartsWith(CommonValues.Default.Network.HttpProtocol)  // HTTPS will be also handled this way
                ? value
                : ThrowArgumentException<string>(CommonResources.Configuration_ERROR_ContainsHttp, value);
        }
        #endregion

        #region Conversion attempt
        /// <summary>
        /// Ensures that the value from the configuration file conforms format of Template Id.
        /// </summary>
        /// <exception cref="ArgumentException"/>
        public static Guid GetValidGuid(this string value)
        {
            return Guid.TryParse(value, out Guid createdGuid)
                ? createdGuid
                : ThrowArgumentException<Guid>(CommonResources.Configuration_ERROR_InvalidTemplateId, value);
        }

        /// <summary>
        /// Ensures that the value from the configuration file is a valid <see cref="Uri"/> address.
        /// </summary>
        /// <exception cref="ArgumentException"/>
        public static Uri GetValidUri(this string value)
        {
            return Uri.TryCreate(value, UriKind.Absolute, out Uri? createdUri) &&
                   createdUri != CommonValues.Default.Models.EmptyUri
                ? createdUri
                : ThrowArgumentException<Uri>(CommonResources.Configuration_ERROR_InvalidUri, value);
        }
        #endregion

        #region Helper methods
        private static T ThrowArgumentException<T>(string errorMessage, string key)
        {
            throw new ArgumentException(string.Format(errorMessage, key));
        }
        #endregion
    }
}