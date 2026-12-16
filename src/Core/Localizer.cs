#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization.Json;

namespace RamSweep
{
    /// <summary>
    /// Localizer
    /// </summary>
    public static class Localizer
    {
        #region Events

        /// <summary>
        /// Occurs when [static property changed].
        /// </summary>
        public static event PropertyChangedEventHandler? StaticPropertyChanged;

        #endregion

        #region Constructors

        static Localizer()
        {
            String = new Localization();

            try
            {
                Culture = new CultureInfo(GetSupportedLanguageName(Settings.Language));
            }
            catch
            {
                Culture = new CultureInfo(Constants.Windows.Locale.Name.English);
            }

            Language = new Language(Culture);
        }

        #endregion

        #region Properties

        /// <summary>
        /// Gets the culture.
        /// </summary>
        /// <value>
        /// The culture.
        /// </value>
        public static CultureInfo Culture
        {
            get { return field; }
            private set
            {
                field = value;
                RaiseStaticPropertyChanged();
            }
        }

        /// <summary>
        /// Gets or sets the language.
        /// </summary>
        /// <value>
        /// The language.
        /// </value>
        public static Language Language
        {
            get { return field; }
            set
            {
                if (field != null && field.Equals(value))
                    return;

                try
                {
                    if (value == null)
                        throw new ArgumentNullException("value");

                    Load(value);

                    Settings.Language = value.Name;
                    Settings.Save();
                }
                catch
                {
                    Settings.Language = Constants.Windows.Locale.Name.English;
                    Settings.Save();

                    throw;
                }

                field = value;

                RaiseStaticPropertyChanged(string.Empty);

                App.ReleaseMemory();
            }
        }

        /// <summary>
        /// Gets the languages.
        /// </summary>
        /// <value>
        /// The languages.
        /// </value>
        public static List<Language> Languages
        {
            get
            {
                try
                {
                    var resourceNames = Assembly.GetExecutingAssembly().GetManifestResourceNames()
                        .Where(file => file.StartsWith(Constants.App.LocalizationResourcePath, StringComparison.OrdinalIgnoreCase) && file.EndsWith(Constants.App.EmbeddedResourcePathExtension, StringComparison.OrdinalIgnoreCase))
                        .Select(file => file.Replace(Constants.App.LocalizationResourcePath, string.Empty).Replace(Constants.App.EmbeddedResourcePathExtension, string.Empty))
                        .OrderBy(file => file)
                        .ToList();

                    try
                    {
                        var localResources = Directory.GetFiles(AppDomain.CurrentDomain.BaseDirectory, string.Format(Culture, "*{0}", Constants.App.EmbeddedResourcePathExtension), SearchOption.TopDirectoryOnly)
                            .Select(Path.GetFileNameWithoutExtension)
                            .ToList();

                        if (localResources.Any())
                            resourceNames.AddRange(localResources);
                    }
                    catch
                    {
                        // ignored
                    }

                    return CultureInfo.GetCultures(CultureTypes.AllCultures)
                        .Where(culture => resourceNames.Contains(culture.EnglishName, StringComparer.OrdinalIgnoreCase))
                        .OrderBy(culture => culture.EnglishName, StringComparer.InvariantCultureIgnoreCase)
                        .Select(culture => new Language(culture))
                        .ToList();
                }
                catch (Exception e)
                {
                    Logger.Error(e);

                    return new List<Language> { new Language(new CultureInfo(Constants.Windows.Locale.Name.English)) };
                }
            }
        }

        /// <summary>
        /// Gets the string
        /// </summary>
        public static Localization String { get; private set; }

        #endregion

        #region Methods

        /// <summary>
        /// Maps a saved language name whose file was split or renamed to the name of its current file.
        /// Serbian ("sr") is now Serbian (Cyrillic) ("sr-Cyrl"), next to Serbian (Latin) ("sr-Latn").
        /// </summary>
        /// <param name="name">The saved language (culture) name.</param>
        /// <returns>The supported language name.</returns>
        internal static string GetSupportedLanguageName(string name)
        {
            return string.Equals(name, "sr", StringComparison.OrdinalIgnoreCase) ? "sr-Cyrl" : name;
        }

        /// <summary>
        /// Finds the available language that matches the first culture it can, walking up to its parents
        /// (es-CL to es, zh-CN to zh-Hans).
        /// </summary>
        /// <param name="available">The available language (culture) names.</param>
        /// <param name="cultures">The cultures to try, in order (the Windows display language first).</param>
        /// <returns>The language name, or null when none matches.</returns>
        internal static string? GetWindowsLanguageName(IEnumerable<string> available, params CultureInfo?[] cultures)
        {
            var names = new HashSet<string>(available ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);

            foreach (var start in cultures ?? new CultureInfo?[0])
            {
                for (var culture = start; culture != null && !string.IsNullOrEmpty(culture.Name); culture = culture.Parent)
                {
                    if (names.Contains(culture.Name))
                        return names.First(name => string.Equals(name, culture.Name, StringComparison.OrdinalIgnoreCase));
                }
            }

            return null;
        }

        private static void Load(Language language)
        {
            Localization localization;

            var localResource = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, string.Format(Culture, "{0}{1}", language.EnglishName, Constants.App.EmbeddedResourcePathExtension));
            var resource = string.Format(Culture, "{0}{1}{2}", Constants.App.LocalizationResourcePath, language.EnglishName, Constants.App.EmbeddedResourcePathExtension);

            using (var stream = File.Exists(localResource) ? File.OpenRead(localResource) : Assembly.GetExecutingAssembly().GetManifestResourceStream(resource))
            {
                try
                {
                    if (stream == null)
                        throw new NullReferenceException();

                    var serializer = new DataContractJsonSerializer(typeof(Localization));

                    localization = (Localization)serializer.ReadObject(stream);
                }
                catch
                {
                    throw new Exception(string.Format(Culture, "The {0} language file is missing or invalid.", language.EnglishName));
                }
            }

            var nullOrEmptyStrings = localization
                .GetType()
                .GetProperties()
                .Where(pi => pi.PropertyType == typeof(string) && string.IsNullOrWhiteSpace((string)pi.GetValue(localization, null)))
                .Select(pi => pi.Name)
                .ToList();

            if (nullOrEmptyStrings.Any())
                throw new Exception(string.Format(Culture, "The {0} language file is invalid. Missing Values: {1}", language.EnglishName, string.Join(", ", nullOrEmptyStrings)));

            Culture = new CultureInfo(language.Name);
            String = localization;
        }

        private static void RaiseStaticPropertyChanged(string? propertyName = null)
        {
            if (StaticPropertyChanged != null)
                StaticPropertyChanged.Invoke(null, new PropertyChangedEventArgs(propertyName));
        }

        #endregion
    }
}
