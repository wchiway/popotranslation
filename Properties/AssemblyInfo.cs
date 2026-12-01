using System.Runtime.CompilerServices;

// Keep platform dependencies injectable in isolated STA checks without exposing a public API.
[assembly: InternalsVisibleTo("PopoTranslation.Wpf.Tests")]
