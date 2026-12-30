package com.webapp.mdmagent

import android.content.ContentProviderOperation
import android.content.Context
import android.provider.ContactsContract
import android.util.Log
import org.json.JSONArray
import java.security.MessageDigest

/**
 * Feature 12: shared work contacts. Writes the organisation's contact list into the phone's address
 * book so staff can reach IT, their manager, support, etc. The agent owns only the contacts it writes
 * (tagged with a marker); it rewrites them when the list changes and never touches the user's own
 * contacts. It only ever adds contacts — it never reads or uploads the user's address book.
 */
object Contacts {
    private const val MARKER = "prime_shield_work"

    /** Syncs the phone's address book to [contacts] (array of {name, phone, email, title}). Rewrites only on change. */
    fun sync(context: Context, contacts: JSONArray) {
        val prefs = Prefs(context)
        val hash = sha256(contacts.toString())
        if (hash == prefs.contactsHash) return   // unchanged since last write
        if (!Telemetry.has(context, android.Manifest.permission.WRITE_CONTACTS)) return

        runCatching { rewrite(context, contacts) }
            .onSuccess { prefs.contactsHash = hash }
            .onFailure { Log.w(MdmApp.TAG, "Work-contact sync failed", it) }
    }

    /** Removes the work contacts when the phone leaves management. */
    fun clear(context: Context) {
        runCatching { rewrite(context, JSONArray()) }
            .onFailure { Log.w(MdmApp.TAG, "Could not remove work contacts", it) }
        Prefs(context).contactsHash = null
    }

    private fun rewrite(context: Context, contacts: JSONArray) {
        val cr = context.contentResolver

        // Remove the contacts we previously wrote (identified by our marker in SYNC1), as a sync adapter
        // so local rows are hard-deleted rather than left tombstoned. Never matches the user's own contacts.
        cr.delete(rawUri(), "${ContactsContract.RawContacts.SYNC1} = ?", arrayOf(MARKER))

        // Insert in batches of whole contacts: back-references resolve only within one applyBatch, so a
        // contact's data rows must stay in the same batch as its raw-contact insert.
        var ops = ArrayList<ContentProviderOperation>()
        var inBatch = 0
        for (i in 0 until contacts.length()) {
            val c = contacts.optJSONObject(i) ?: continue
            val name = c.optString("name").takeIf { it.isNotBlank() } ?: continue
            val phone = c.optString("phone").takeIf { it.isNotBlank() } ?: continue
            val email = c.optString("email").takeIf { it.isNotBlank() }
            val title = c.optString("title").takeIf { it.isNotBlank() }

            val raw = ops.size
            ops.add(ContentProviderOperation.newInsert(rawUri())
                .withValue(ContactsContract.RawContacts.ACCOUNT_TYPE, null)
                .withValue(ContactsContract.RawContacts.ACCOUNT_NAME, null)
                .withValue(ContactsContract.RawContacts.SYNC1, MARKER)
                .build())
            ops.add(dataInsert(raw)
                .withValue(ContactsContract.Data.MIMETYPE, ContactsContract.CommonDataKinds.StructuredName.CONTENT_ITEM_TYPE)
                .withValue(ContactsContract.CommonDataKinds.StructuredName.DISPLAY_NAME, name)
                .build())
            ops.add(dataInsert(raw)
                .withValue(ContactsContract.Data.MIMETYPE, ContactsContract.CommonDataKinds.Phone.CONTENT_ITEM_TYPE)
                .withValue(ContactsContract.CommonDataKinds.Phone.NUMBER, phone)
                .withValue(ContactsContract.CommonDataKinds.Phone.TYPE, ContactsContract.CommonDataKinds.Phone.TYPE_WORK)
                .build())
            if (email != null) ops.add(dataInsert(raw)
                .withValue(ContactsContract.Data.MIMETYPE, ContactsContract.CommonDataKinds.Email.CONTENT_ITEM_TYPE)
                .withValue(ContactsContract.CommonDataKinds.Email.ADDRESS, email)
                .withValue(ContactsContract.CommonDataKinds.Email.TYPE, ContactsContract.CommonDataKinds.Email.TYPE_WORK)
                .build())
            if (title != null) ops.add(dataInsert(raw)
                .withValue(ContactsContract.Data.MIMETYPE, ContactsContract.CommonDataKinds.Organization.CONTENT_ITEM_TYPE)
                .withValue(ContactsContract.CommonDataKinds.Organization.TITLE, title)
                .build())

            if (++inBatch >= 80) {
                cr.applyBatch(ContactsContract.AUTHORITY, ops)
                ops = ArrayList(); inBatch = 0
            }
        }
        if (ops.isNotEmpty()) cr.applyBatch(ContactsContract.AUTHORITY, ops)
    }

    private fun rawUri() = ContactsContract.RawContacts.CONTENT_URI.buildUpon()
        .appendQueryParameter(ContactsContract.CALLER_IS_SYNCADAPTER, "true").build()

    /** A Data-row insert whose RAW_CONTACT_ID back-references the raw-contact insert at result index [rawResult]. */
    private fun dataInsert(rawResult: Int): ContentProviderOperation.Builder {
        val dataUri = ContactsContract.Data.CONTENT_URI.buildUpon()
            .appendQueryParameter(ContactsContract.CALLER_IS_SYNCADAPTER, "true").build()
        return ContentProviderOperation.newInsert(dataUri)
            .withValueBackReference(ContactsContract.Data.RAW_CONTACT_ID, rawResult)
    }

    private fun sha256(text: String): String =
        MessageDigest.getInstance("SHA-256").digest(text.toByteArray()).joinToString("") { "%02x".format(it) }
}
