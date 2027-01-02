using System;
using System.Collections.Generic;

namespace PocketMail.Protocol
{
    public enum ContactPhoneKind
    {
        Home = 0,
        Mobile = 1,
        Work = 2,
        Other = 3,
        Pager = 4,
        BusinessFax = 5,
        HomeFax = 6,
        Company = 7,
        Assistant = 8,
        Radio = 9
    }

    public enum ContactEmailKind
    {
        Personal = 0,
        Work = 1,
        Other = 2
    }

    public enum ContactAddressKind
    {
        Home = 0,
        Work = 1,
        Other = 2
    }

    public sealed class ContactPhoneNumber
    {
        public string Number { get; set; }
        public ContactPhoneKind Kind { get; set; }
        public string Description { get; set; }

        public ContactPhoneNumber()
        {
            Number = string.Empty;
            Description = string.Empty;
        }
    }

    public sealed class ContactEmailAddress
    {
        public string Address { get; set; }
        public ContactEmailKind Kind { get; set; }
        public string Description { get; set; }

        public ContactEmailAddress()
        {
            Address = string.Empty;
            Description = string.Empty;
        }
    }

    public sealed class ContactPostalAddress
    {
        public string StreetAddress { get; set; }
        public string Locality { get; set; }
        public string Region { get; set; }
        public string Country { get; set; }
        public string PostalCode { get; set; }
        public ContactAddressKind Kind { get; set; }
        public string Description { get; set; }

        public ContactPostalAddress()
        {
            StreetAddress = string.Empty;
            Locality = string.Empty;
            Region = string.Empty;
            Country = string.Empty;
            PostalCode = string.Empty;
            Description = string.Empty;
        }
    }

    public sealed class ContactWebsiteLink
    {
        public string Url { get; set; }
        public string Description { get; set; }

        public ContactWebsiteLink()
        {
            Url = string.Empty;
            Description = string.Empty;
        }
    }

    /// <summary>One vCard contact parsed from a .vcf file.</summary>
    public sealed class ContactCard
    {
        public string Uid { get; set; }
        public string FormattedName { get; set; }
        public string FirstName { get; set; }
        public string LastName { get; set; }
        public string MiddleName { get; set; }
        public string NamePrefix { get; set; }
        public string NameSuffix { get; set; }
        public string Nickname { get; set; }
        public string Notes { get; set; }
        public string Company { get; set; }
        public string Department { get; set; }
        public string JobTitle { get; set; }
        public DateTime? Birthday { get; set; }
        public string BirthdayRaw { get; set; }
        public List<ContactPhoneNumber> Phones { get; set; }
        public List<ContactEmailAddress> Emails { get; set; }
        public List<ContactPostalAddress> Addresses { get; set; }
        public List<ContactWebsiteLink> Websites { get; set; }

        public ContactCard()
        {
            Uid = string.Empty;
            FormattedName = string.Empty;
            FirstName = string.Empty;
            LastName = string.Empty;
            MiddleName = string.Empty;
            NamePrefix = string.Empty;
            NameSuffix = string.Empty;
            Nickname = string.Empty;
            Notes = string.Empty;
            Company = string.Empty;
            Department = string.Empty;
            JobTitle = string.Empty;
            BirthdayRaw = string.Empty;
            Phones = new List<ContactPhoneNumber>();
            Emails = new List<ContactEmailAddress>();
            Addresses = new List<ContactPostalAddress>();
            Websites = new List<ContactWebsiteLink>();
        }

        /// <summary>Best display name available: FN, structured name, company, e-mail, phone.</summary>
        public string GetDisplayName()
        {
            if (!string.IsNullOrWhiteSpace(FormattedName)) return FormattedName.Trim();
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(NamePrefix)) parts.Add(NamePrefix.Trim());
            if (!string.IsNullOrWhiteSpace(FirstName)) parts.Add(FirstName.Trim());
            if (!string.IsNullOrWhiteSpace(MiddleName)) parts.Add(MiddleName.Trim());
            if (!string.IsNullOrWhiteSpace(LastName)) parts.Add(LastName.Trim());
            if (!string.IsNullOrWhiteSpace(NameSuffix)) parts.Add(NameSuffix.Trim());
            if (parts.Count > 0) return string.Join(" ", parts.ToArray());
            if (!string.IsNullOrWhiteSpace(Company)) return Company.Trim();
            if (Emails.Count > 0 && !string.IsNullOrWhiteSpace(Emails[0].Address)) return Emails[0].Address.Trim();
            if (Phones.Count > 0 && !string.IsNullOrWhiteSpace(Phones[0].Number)) return Phones[0].Number.Trim();
            return "(未命名联系人)";
        }
    }
}
