using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace MarginDesktop.Core
{
    public static class EndpointResolver
    {
        public static string ResolveProviderEndpoint(string defaultUrl, string configuredUrl)
        {
            Uri fallback = new Uri(defaultUrl, UriKind.Absolute);
            string raw = (configuredUrl ?? "").Trim();
            if (raw.Length == 0)
            {
                return fallback.AbsoluteUri;
            }
            if (!raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                raw = "https://" + raw;
            }

            Uri configured;
            if (!Uri.TryCreate(raw, UriKind.Absolute, out configured))
            {
                return fallback.AbsoluteUri;
            }

            string defaultPath = fallback.AbsolutePath;
            if (configured.AbsolutePath == "/")
            {
                var builder = new UriBuilder(configured);
                builder.Path = defaultPath;
                return builder.Uri.AbsoluteUri;
            }

            string trimmedPath = configured.AbsolutePath.TrimEnd('/');
            string endpointSuffix = "";
            if (defaultPath.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
            {
                endpointSuffix = "/chat/completions";
            }
            else if (defaultPath.EndsWith("/messages", StringComparison.OrdinalIgnoreCase))
            {
                endpointSuffix = "/messages";
            }

            if (endpointSuffix.Length > 0 && Regex.IsMatch(trimmedPath, @"(?:^|/)v1$", RegexOptions.IgnoreCase))
            {
                var builder = new UriBuilder(configured);
                builder.Path = trimmedPath + endpointSuffix;
                return builder.Uri.AbsoluteUri;
            }

            return configured.AbsoluteUri;
        }

        public static string ResolveDefaultEndpointForProvider(ProviderConfigData provider)
        {
            if (provider == null)
            {
                return BuiltinCatalog.GetPreset("openai").DefaultEndpoint;
            }
            if (string.Equals(provider.Protocol, "anthropic-messages", StringComparison.OrdinalIgnoreCase))
            {
                return BuiltinCatalog.GetPreset("anthropic").DefaultEndpoint;
            }
            if (string.Equals(provider.Protocol, "deeplx", StringComparison.OrdinalIgnoreCase))
            {
                return BuiltinCatalog.GetPreset("deeplx").DefaultEndpoint;
            }
            if (string.Equals(provider.Protocol, "google-web", StringComparison.OrdinalIgnoreCase))
            {
                return BuiltinCatalog.GetPreset("google-free").DefaultEndpoint;
            }
            return BuiltinCatalog.GetPreset(provider.Preset).DefaultEndpoint;
        }

        public static string ResolveEndpointForProvider(ProviderConfigData provider)
        {
            string defaultUrl = ResolveDefaultEndpointForProvider(provider);
            return ResolveProviderEndpoint(defaultUrl, provider != null ? provider.BaseUrl : null);
        }

        public static List<string> ResolveDeepLxEndpoints(ProviderConfigData provider)
        {
            string defaultUrl = BuiltinCatalog.GetPreset("deeplx").DefaultEndpoint;
            var rawCandidates = new List<string>();
            if (provider != null)
            {
                if (provider.Endpoints != null && provider.Endpoints.Count > 0)
                {
                    rawCandidates.AddRange(MarginConfigImporter.SplitMultiValues(provider.Endpoints));
                }
                if (rawCandidates.Count == 0 && !string.IsNullOrWhiteSpace(provider.BaseUrl))
                {
                    rawCandidates.AddRange(MarginConfigImporter.SplitMultiValues(provider.BaseUrl));
                }
            }
            if (rawCandidates.Count == 0)
            {
                return new List<string> { defaultUrl };
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var outList = new List<string>();
            for (int i = 0; i < rawCandidates.Count; i++)
            {
                string resolved = ResolveProviderEndpoint(defaultUrl, rawCandidates[i]);
                if (seen.Add(resolved))
                {
                    outList.Add(resolved);
                }
            }
            return outList.Count > 0 ? outList : new List<string> { defaultUrl };
        }
    }
}
