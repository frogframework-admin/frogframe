# Send with WhatsApp

The **WhatsApp** button is available on `SalesInvoice`, `Quotation`, and `PurchaseOrder`. It opens the recipient's chat with a message and PDF. **The user must press send in WhatsApp.** This uses no WhatsApp API.

## Three ways to send

| Device | What happens |
|---|---|
| Computer with the extension | WhatsApp Web opens with the PDF attached and the message as its caption |
| Computer without the extension | WhatsApp Web opens with the message and the PDF downloads; drag the PDF into the chat |
| Phone | **Share PDF** opens the share sheet (HTTPS required); **Open WhatsApp** opens the chat with the message |

## Install the extension (Chrome or Edge, once per computer)

1. Click **WhatsApp** on a document, then click **Download extension**.
2. Extract the ZIP to a permanent folder, such as Documents. Do not move it after installation.
3. Open `chrome://extensions` (or `edge://extensions`) and enable **Developer mode**.
4. Click **Load unpacked** and select the `frogframe-whatsapp` folder.
5. Open https://web.whatsapp.com and link your phone.
6. Reload FrogFrame. The WhatsApp drawer should show **Extension active**.

The ZIP is built for the FrogFrame address currently open in your browser. If that address changes, download and install the extension again.

## Phone numbers

The order used is: the contact's mobile number on the document (quotation), the **Primary contact** mobile number, then the customer or supplier phone number. Other available numbers can be selected, and a number can be entered manually.

`0812…`, `+62 (0)812…`, and `812…` are normalized to `62812…`. For other countries, set `Chat:CountryCode` for stored local-format numbers. A number typed without `+` in the drawer is treated as an Indonesian number.

## Customize the message

- For one message, edit it in the drawer.
- To change the default, update the translation key `print:SalesInvoice.chatMessage` (also `Quotation` and `PurchaseOrder`) for each language.

Placeholders include `{name}`, `{title}`, `{party}`, and document fields such as `{grand_total}`. A line with an empty placeholder is omitted. The message language follows the recipient's **Print language** and can be changed in the drawer.

For another DocType, set `chatMessage` in `printFormat` and `phoneFields` on the `party` definition:

```json
"party": [{ "field": "customer", "phoneFields": ["primary_contact.mobile", "phone"] }],
"chatMessage": "Dear {party},\n\nPlease find {name} attached."
```

## Security and limitations

- The extension never presses send and does not read chat contents. It only receives a document from your FrogFrame address.
- If the user clicks or types in WhatsApp before the PDF is attached, the extension stops and asks for confirmation so the PDF is not attached to another chat.
- The document history records who opened WhatsApp, when, and the number. FrogFrame cannot tell whether the message was actually sent.
- This is not an official WhatsApp product. WhatsApp may restrict numbers that use unofficial tools, and the extension may stop working if WhatsApp changes its interface. The no-extension method remains available.

## Checklist

| Check | Area |
|---|---|
| `SalesInvoice`, `Quotation`, `PurchaseOrder`: WhatsApp button, phone number, and message | |
| Customer with English print language: message and PDF are in English | |
| Draft document: warning is shown | |
| With extension: PDF and message are in the intended chat | |
| Without extension: PDF downloads and chat opens | |
| Phone: Share PDF | |
