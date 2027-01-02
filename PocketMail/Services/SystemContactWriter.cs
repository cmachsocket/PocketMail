using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using PocketMail.Models;
using PocketMail.Protocol;
using Windows.ApplicationModel.Contacts;
using WinPhoneKind = Windows.ApplicationModel.Contacts.ContactPhoneKind;
using WinEmailKind = Windows.ApplicationModel.Contacts.ContactEmailKind;
using WinAddressKind = Windows.ApplicationModel.Contacts.ContactAddressKind;

namespace PocketMail.Services
{
    /// <summary>
    /// Writes parsed vCard contacts into a dedicated Windows contact list (visible in the system People
    /// app). Re-importing updates existing contacts by stable RemoteId.
    /// </summary>
    public sealed class SystemContactWriter : ISystemContactWriter
    {
        public async Task<SystemWriteResult> ImportAsync(IList<ContactCard> contacts, string listName, CancellationToken ct)
        {
            var result = new SystemWriteResult();
            if (contacts == null || contacts.Count == 0) return result;
            if (string.IsNullOrWhiteSpace(listName)) listName = "轻邮导入";
            listName = listName.Trim();

            // AppContactsReadWrite allows a normal packaged app to manage its own contact list; AllContactsReadWrite
            // is restricted to apps specially provisioned by Microsoft and throws E_ACCESSDENIED for third-party apps.
            ContactStore store = await ContactManager.RequestStoreAsync(ContactStoreAccessType.AppContactsReadWrite);
            ContactList list = await GetOrCreateListAsync(store, listName);

            for (int i = 0; i < contacts.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                ContactCard card = contacts[i];
                string label = card.GetDisplayName();
                try
                {
                    string remoteId = ImportIdentity.ContactRemoteId(card);
                    Contact contact = null;
                    try { contact = await list.GetContactFromRemoteIdAsync(remoteId); }
                    catch { contact = null; }
                    bool isUpdate = contact != null;
                    if (contact == null) contact = new Contact();
                    contact.RemoteId = remoteId;
                    ApplyFields(contact, card);
                    await list.SaveContactAsync(contact);
                    if (isUpdate) result.Updated++;
                    else result.Imported++;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    result.Failed++;
                    result.Errors.Add(label + "：" + ex.Message);
                }
            }
            return result;
        }

        private static async Task<ContactList> GetOrCreateListAsync(ContactStore store, string listName)
        {
            IReadOnlyList<ContactList> lists = await store.FindContactListsAsync();
            ContactList found = null;
            if (lists != null)
            {
                for (int i = 0; i < lists.Count; i++)
                {
                    if (string.Equals(lists[i].DisplayName, listName, StringComparison.OrdinalIgnoreCase))
                    {
                        found = lists[i];
                        break;
                    }
                }
            }
            if (found == null)
            {
                found = await store.CreateContactListAsync(listName);
            }
            try
            {
                bool changed = false;
                if (found.OtherAppReadAccess != ContactListOtherAppReadAccess.Full)
                {
                    found.OtherAppReadAccess = ContactListOtherAppReadAccess.Full;
                    changed = true;
                }
                if (found.OtherAppWriteAccess != ContactListOtherAppWriteAccess.SystemOnly)
                {
                    found.OtherAppWriteAccess = ContactListOtherAppWriteAccess.SystemOnly;
                    changed = true;
                }
                if (changed) await found.SaveAsync();
            }
            catch
            {
                // Visibility adjustment is best-effort; the list itself still works.
            }
            return found;
        }

        private static void ApplyFields(Contact contact, ContactCard card)
        {
            string displayName = card.GetDisplayName();
            contact.Name = displayName;
            contact.FirstName = card.FirstName ?? string.Empty;
            contact.LastName = card.LastName ?? string.Empty;
            contact.MiddleName = card.MiddleName ?? string.Empty;
            contact.HonorificNamePrefix = card.NamePrefix ?? string.Empty;
            contact.HonorificNameSuffix = card.NameSuffix ?? string.Empty;
            SetNickname(contact, card.Nickname);
            contact.Notes = card.Notes ?? string.Empty;

            contact.Phones.Clear();
            for (int i = 0; i < card.Phones.Count; i++)
            {
                ContactPhoneNumber source = card.Phones[i];
                if (string.IsNullOrWhiteSpace(source.Number)) continue;
                contact.Phones.Add(new ContactPhone
                {
                    Number = source.Number.Trim(),
                    Kind = (WinPhoneKind)(int)source.Kind,
                    Description = source.Description ?? string.Empty
                });
            }

            contact.Emails.Clear();
            for (int i = 0; i < card.Emails.Count; i++)
            {
                ContactEmailAddress source = card.Emails[i];
                if (string.IsNullOrWhiteSpace(source.Address)) continue;
                contact.Emails.Add(new ContactEmail
                {
                    Address = source.Address.Trim(),
                    Kind = (WinEmailKind)(int)source.Kind,
                    Description = source.Description ?? string.Empty
                });
            }

            contact.Addresses.Clear();
            for (int i = 0; i < card.Addresses.Count; i++)
            {
                ContactPostalAddress source = card.Addresses[i];
                contact.Addresses.Add(new ContactAddress
                {
                    StreetAddress = source.StreetAddress ?? string.Empty,
                    Locality = source.Locality ?? string.Empty,
                    Region = source.Region ?? string.Empty,
                    Country = source.Country ?? string.Empty,
                    PostalCode = source.PostalCode ?? string.Empty,
                    Kind = (WinAddressKind)(int)source.Kind,
                    Description = source.Description ?? string.Empty
                });
            }

            contact.Websites.Clear();
            for (int i = 0; i < card.Websites.Count; i++)
            {
                ContactWebsiteLink source = card.Websites[i];
                if (string.IsNullOrWhiteSpace(source.Url)) continue;
                Uri uri;
                if (!Uri.TryCreate(source.Url.Trim(), UriKind.Absolute, out uri)) continue;
                if (!string.Equals(uri.Scheme, "http", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase)) continue;
                contact.Websites.Add(new ContactWebsite
                {
                    Uri = uri,
                    Description = source.Description ?? string.Empty
                });
            }

            contact.JobInfo.Clear();
            if (!string.IsNullOrWhiteSpace(card.Company) || !string.IsNullOrWhiteSpace(card.Department) || !string.IsNullOrWhiteSpace(card.JobTitle))
            {
                contact.JobInfo.Add(new ContactJobInfo
                {
                    CompanyName = card.Company ?? string.Empty,
                    Department = card.Department ?? string.Empty,
                    Title = card.JobTitle ?? string.Empty
                });
            }

            contact.ImportantDates.Clear();
            if (card.Birthday.HasValue)
            {
                DateTime birthday = card.Birthday.Value;
                contact.ImportantDates.Add(new ContactDate
                {
                    Year = (int?)birthday.Year,
                    Month = (uint?)birthday.Month,
                    Day = (uint?)birthday.Day,
                    Kind = ContactDateKind.Birthday
                });
            }
        }

        private static void SetNickname(Contact contact, string nickname)
        {
            if (!string.IsNullOrWhiteSpace(nickname)) contact.Nickname = nickname.Trim();
            else contact.Nickname = string.Empty;
        }
    }
}
