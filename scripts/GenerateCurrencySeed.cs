using System.Text;

const string iso4217 = """
AED|UAE Dirham|2
AFN|Afghani|2
ALL|Lek|2
AMD|Armenian Dram|2
AOA|Kwanza|2
ARS|Argentine Peso|2
AUD|Australian Dollar|2
AWG|Aruban Florin|2
AZN|Azerbaijan Manat|2
BAM|Convertible Mark|2
BBD|Barbados Dollar|2
BDT|Taka|2
BHD|Bahraini Dinar|3
BIF|Burundi Franc|0
BMD|Bermudian Dollar|2
BND|Brunei Dollar|2
BOB|Boliviano|2
BOV|Mvdol|2
BRL|Brazilian Real|2
BSD|Bahamian Dollar|2
BTN|Ngultrum|2
BWP|Pula|2
BYN|Belarusian Ruble|2
BZD|Belize Dollar|2
CAD|Canadian Dollar|2
CDF|Congolese Franc|2
CHE|WIR Euro|2
CHF|Swiss Franc|2
CHW|WIR Franc|2
CLF|Unidad de Fomento|4
CLP|Chilean Peso|0
CNY|Yuan Renminbi|2
COP|Colombian Peso|2
COU|Unidad de Valor Real|2
CRC|Costa Rican Colon|2
CUP|Cuban Peso|2
CVE|Cabo Verde Escudo|2
CZK|Czech Koruna|2
DJF|Djibouti Franc|0
DKK|Danish Krone|2
DOP|Dominican Peso|2
DZD|Algerian Dinar|2
EGP|Egyptian Pound|2
ERN|Nakfa|2
ETB|Ethiopian Birr|2
EUR|Euro|2
FJD|Fiji Dollar|2
FKP|Falkland Islands Pound|2
GBP|Pound Sterling|2
GEL|Lari|2
GHS|Ghana Cedi|2
GIP|Gibraltar Pound|2
GMD|Dalasi|2
GNF|Guinean Franc|0
GTQ|Quetzal|2
GYD|Guyana Dollar|2
HKD|Hong Kong Dollar|2
HNL|Lempira|2
HTG|Gourde|2
HUF|Forint|2
IDR|Rupiah|2
ILS|New Israeli Sheqel|2
INR|Indian Rupee|2
IQD|Iraqi Dinar|3
IRR|Iranian Rial|2
ISK|Iceland Krona|0
JMD|Jamaican Dollar|2
JOD|Jordanian Dinar|3
JPY|Yen|0
KES|Kenyan Shilling|2
KGS|Som|2
KHR|Riel|2
KMF|Comorian Franc|0
KPW|North Korean Won|2
KRW|Won|0
KWD|Kuwaiti Dinar|3
KYD|Cayman Islands Dollar|2
KZT|Tenge|2
LAK|Lao Kip|2
LBP|Lebanese Pound|2
LKR|Sri Lanka Rupee|2
LRD|Liberian Dollar|2
LSL|Loti|2
LYD|Libyan Dinar|3
MAD|Moroccan Dirham|2
MDL|Moldovan Leu|2
MGA|Malagasy Ariary|2
MKD|Denar|2
MMK|Kyat|2
MNT|Tugrik|2
MOP|Pataca|2
MRU|Ouguiya|2
MUR|Mauritius Rupee|2
MVR|Rufiyaa|2
MWK|Malawi Kwacha|2
MXN|Mexican Peso|2
MXV|Mexican Unidad de Inversion (UDI)|2
MYR|Malaysian Ringgit|2
MZN|Mozambique Metical|2
NAD|Namibia Dollar|2
NGN|Naira|2
NIO|Cordoba Oro|2
NOK|Norwegian Krone|2
NPR|Nepalese Rupee|2
NZD|New Zealand Dollar|2
OMR|Rial Omani|3
PAB|Balboa|2
PEN|Sol|2
PGK|Kina|2
PHP|Philippine Peso|2
PKR|Pakistan Rupee|2
PLN|Zloty|2
PYG|Guarani|0
QAR|Qatari Rial|2
RON|Romanian Leu|2
RSD|Serbian Dinar|2
RUB|Russian Ruble|2
RWF|Rwanda Franc|0
SAR|Saudi Riyal|2
SBD|Solomon Islands Dollar|2
SCR|Seychelles Rupee|2
SDG|Sudanese Pound|2
SEK|Swedish Krona|2
SGD|Singapore Dollar|2
SHP|Saint Helena Pound|2
SLE|Leone|2
SOS|Somali Shilling|2
SRD|Surinam Dollar|2
SSP|South Sudanese Pound|2
STN|Dobra|2
SVC|El Salvador Colon|2
SYP|Syrian Pound|2
SZL|Lilangeni|2
THB|Baht|2
TJS|Somoni|2
TMT|Turkmenistan New Manat|2
TND|Tunisian Dinar|3
TOP|Pa’anga|2
TRY|Turkish Lira|2
TTD|Trinidad and Tobago Dollar|2
TWD|New Taiwan Dollar|2
TZS|Tanzanian Shilling|2
UAH|Hryvnia|2
UGX|Uganda Shilling|0
USD|US Dollar|2
USN|US Dollar (Next day)|2
UYI|Uruguay Peso en Unidades Indexadas (UI)|0
UYU|Peso Uruguayo|2
UYW|Unidad Previsional|4
UZS|Uzbekistan Sum|2
VED|Bolívar Soberano|2
VES|Bolívar Soberano|2
VND|Dong|0
VUV|Vatu|0
WST|Tala|2
XAD|Arab Accounting Dinar|2
XAF|CFA Franc BEAC|0
XCD|East Caribbean Dollar|2
XCG|Caribbean Guilder|2
XOF|CFA Franc BCEAO|0
XPF|CFP Franc|0
YER|Yemeni Rial|2
ZAR|Rand|2
ZMW|Zambian Kwacha|2
ZWG|Zimbabwe Gold|2
""";

var symbols = new Dictionary<string, string>
{
    ["AED"] = "د.إ", ["AUD"] = "A$", ["BRL"] = "R$", ["CAD"] = "C$",
    ["CNY"] = "¥", ["EUR"] = "€", ["GBP"] = "£", ["HKD"] = "HK$",
    ["IDR"] = "Rp", ["ILS"] = "₪", ["INR"] = "₹", ["JPY"] = "¥",
    ["KRW"] = "₩", ["MXN"] = "Mex$", ["PHP"] = "₱", ["PKR"] = "₨",
    ["PLN"] = "zł", ["RUB"] = "₽", ["SAR"] = "﷼", ["SGD"] = "S$",
    ["THB"] = "฿", ["TRY"] = "₺", ["TWD"] = "NT$", ["UAH"] = "₴",
    ["USD"] = "$", ["VND"] = "₫", ["XAF"] = "FCFA", ["XOF"] = "CFA",
    ["ZAR"] = "R",
};

static string Sql(string value) => "'" + value.Replace("'", "''") + "'";

var rows = iso4217.Split('\n', StringSplitOptions.RemoveEmptyEntries)
    .Select(line => line.Split('|'))
    .Select(parts => (Code: parts[0], Name: parts[1], Decimals: int.Parse(parts[2])))
    .ToArray();

if (rows.Length != 165 || rows.Select(row => row.Code).Distinct(StringComparer.Ordinal).Count() != rows.Length)
    throw new InvalidOperationException("The ISO 4217 currency list must contain 165 unique codes.");

var values = string.Join(",\n", rows.Select(row =>
    $"    ({Sql(row.Code)}, {Sql(row.Name)}, {Sql(symbols.GetValueOrDefault(row.Code, row.Code))}, {row.Decimals})"));

var sql = $$"""
-- ISO 4217 currency seed for any tenant.
-- Source: SIX (ISO 4217 Maintenance Agency), https://www.six-group.com/dam/download/financial-information/data-center/iso-currrency/lists/list-one.xml
-- Published 2026-09-17.
-- Entries without a numeric minor-unit value are excluded. Pass psql variables tenant and owner.
BEGIN;

INSERT INTO frogframe_documents (tenant_id, doctype, name, owner, docstatus, created, modified, modified_by, version, schema_version, data)
SELECT :'tenant', 'Currency', v.code, :'owner', 0, NOW(), NOW(), :'owner', 1, 1,
       jsonb_build_object('currency_code', v.code, 'currency_name', v.currency_name, 'symbol', v.symbol, 'decimals', v.decimals, 'is_active', true)
FROM (VALUES
{{values}}
) AS v(code, currency_name, symbol, decimals)
ON CONFLICT (tenant_id, doctype, name) DO UPDATE
SET data = EXCLUDED.data, modified = NOW(), modified_by = EXCLUDED.modified_by;

COMMIT;
""";

Directory.CreateDirectory("deploy/sql");
File.WriteAllText("deploy/sql/seed-currencies.sql", sql, new UTF8Encoding(false));
Console.WriteLine($"Generated deploy/sql/seed-currencies.sql with {rows.Length} currencies.");

var migration = $$"""
-- Seed ISO 4217 currencies for every registered and future tenant.
CREATE OR REPLACE FUNCTION frogframe_seed_tenant_currencies(p_tenant_id text)
RETURNS void
LANGUAGE plpgsql
AS $seed$
BEGIN
    INSERT INTO frogframe_documents (tenant_id, doctype, name, owner, docstatus, created, modified, modified_by, version, schema_version, data)
    SELECT p_tenant_id, 'Currency', v.code, 'system', 0, NOW(), NOW(), 'system', 1, 1,
           jsonb_build_object('currency_code', v.code, 'currency_name', v.currency_name, 'symbol', v.symbol, 'decimals', v.decimals, 'is_active', true)
    FROM (VALUES
{{values}}
    ) AS v(code, currency_name, symbol, decimals)
    ON CONFLICT (tenant_id, doctype, name) DO NOTHING;
END
$seed$;

CREATE OR REPLACE FUNCTION frogframe_seed_currencies_for_new_tenant()
RETURNS trigger
LANGUAGE plpgsql
AS $trigger$
BEGIN
    PERFORM frogframe_seed_tenant_currencies(NEW.id);
    RETURN NEW;
END
$trigger$;

DROP TRIGGER IF EXISTS trg_seed_currencies_for_new_tenant ON frogframe_tenants;
CREATE TRIGGER trg_seed_currencies_for_new_tenant
AFTER INSERT ON frogframe_tenants
FOR EACH ROW
EXECUTE FUNCTION frogframe_seed_currencies_for_new_tenant();

SELECT frogframe_seed_tenant_currencies(id) FROM frogframe_tenants;
""";

File.WriteAllText("src/Apps.Erp/Migrations/1005_seed_currencies.sql", migration, new UTF8Encoding(false));
Console.WriteLine($"Generated src/Apps.Erp/Migrations/1005_seed_currencies.sql with {rows.Length} currencies.");
