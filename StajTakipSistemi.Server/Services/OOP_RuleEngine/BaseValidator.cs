using System;
using System.Text.RegularExpressions;
using StajTakipSistemi.Server.Models.Domain;

namespace StajTakipSistemi.Server.Services.OOP_RuleEngine
{
    // Soyutlama (Abstraction) & Strategy Pattern: Tüm doğrulama kuralları bu ortak arayüzü uygular; kural motoru kuralların iç detayını bilmeden sadece Evaluate() çağırır.
    public interface IValidationRule
    {
        string RuleName { get; }
        string Category { get; }
        RuleResult Evaluate(InternshipDocument document, StudentDatasetRecord? dbRecord);
    }

    // Soyutlama + Kalıtım Tabanı (Template): Doğrudan new'lenemez; 13 kural sınıfının ortak Success/Warning/Error ve Regex yardımcıları kod tekrarını önlemek için burada toplanır.
    public abstract class BaseValidator : IValidationRule
    {
        public abstract string RuleName { get; }
        public abstract string Category { get; }

        // Çok Biçimlilik (Polymorphism): Her alt sınıf bu soyut metodu kendi iş kuralına göre override eder.
        public abstract RuleResult Evaluate(InternshipDocument document, StudentDatasetRecord? dbRecord);

        // Kapsülleme (protected): Yardımcı metotlar yalnızca BaseValidator'dan kalıtım alan alt sınıflara açıktır, dış dünyaya kapalıdır.
        protected static bool MatchRegex(string? input, string pattern)
        {
            if (string.IsNullOrWhiteSpace(input))
                return false;
            return Regex.IsMatch(input.Trim(), pattern, RegexOptions.IgnoreCase);
        }

        protected static RuleResult Success(string ruleName, string category, string message, string? field = null)
        {
            return new RuleResult
            {
                RuleName = ruleName,
                Category = category,
                IsValid = true,
                Severity = RuleSeverity.Success,
                Message = message,
                FieldName = field
            };
        }

        protected static RuleResult Warning(string ruleName, string category, string message, string? suggestion = null, string? field = null)
        {
            return new RuleResult
            {
                RuleName = ruleName,
                Category = category,
                IsValid = false,
                Severity = RuleSeverity.Warning,
                Message = message,
                Suggestion = suggestion,
                FieldName = field
            };
        }

        protected static RuleResult Error(string ruleName, string category, string message, string? suggestion = null, string? field = null)
        {
            return new RuleResult
            {
                RuleName = ruleName,
                Category = category,
                IsValid = false,
                Severity = RuleSeverity.Error,
                Message = message,
                Suggestion = suggestion,
                FieldName = field
            };
        }
    }
}
