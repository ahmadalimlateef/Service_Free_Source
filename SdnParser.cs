using System.Data;
using System.Globalization;
using System.Xml.Linq;
using OFACSdnService.Models;

namespace OFACSdnService;

public static class SdnParser
{
    // ================================================================
    // OFAC SDN LIST
    // ================================================================
    public static List<SdnFlatEntry> ParseOfac(string xmlContent, ILogger logger)
        => ParseSdnFormat(xmlContent, "OFAC", logger);

    // ================================================================
    // CONSOLIDATED LIST (same XML structure as OFAC)
    // ================================================================
    public static List<SdnFlatEntry> ParseConsolidated(string xmlContent, ILogger logger)
        => ParseSdnFormat(xmlContent, "CONSOLIDATED", logger);

    // ================================================================
    // EU EURO LIST
    // ================================================================
    public static List<SdnFlatEntry> ParseEuroList(string xmlContent, ILogger logger)
    {
        var results = new List<SdnFlatEntry>();
        XDocument xDoc;
        try { xDoc = XDocument.Parse(xmlContent); }
        catch (Exception ex) { logger.LogError(ex, "EURO LIST parse failed"); return results; }

        XNamespace ns = xDoc.Root?.Name.Namespace ?? XNamespace.None;
        foreach (var e in xDoc.Root?.Elements(ns + "sanctionEntity") ?? [])
        {
            var uid = A(e, "logicalId");
            try
            {
                var names = e.Elements(ns + "nameAlias")
                    .Select(n => A(n, "wholeName") is { Length: > 0 } w ? w
                               : Join(" ", A(n, "firstName"), A(n, "middleName"), A(n, "lastName")))
                    .Where(n => n.Length > 0).ToList();
                if (names.Count == 0) continue;

                var titles    = e.Elements(ns + "nameAlias").Select(n => A(n, "title")).Where(v => v.Length > 0).Distinct();
                var functions = e.Elements(ns + "nameAlias").Select(n => A(n, "function")).Where(v => v.Length > 0).Distinct();
                var genders   = e.Elements(ns + "nameAlias").Select(n => A(n, "gender")).Where(v => v.Length > 0).Distinct();

                var dobs = e.Elements(ns + "birthdate").Select(b =>
                    A(b, "birthdate") is { Length: > 0 } d ? FormatDateStr(d, null) : A(b, "year")).Where(v => v.Length > 0).Distinct();

                var pobs = e.Elements(ns + "birthdate").Select(b =>
                {
                    var vals = new List<string>();
                    LabelAppend(vals, "Place",   A(b, "place"));
                    LabelAppend(vals, "City",    A(b, "city"));
                    LabelAppend(vals, "Region",  A(b, "region"));
                    LabelAppend(vals, "Country", A(b, "countryDescription"));
                    return string.Join(", ", vals);
                }).Where(v => v.Length > 0).Distinct();

                var ids = e.Elements(ns + "identification").Select(i => Join(" - ",
                    A(i, "identificationTypeDescription"), A(i, "number"), A(i, "countryDescription"),
                    A(i, "issueDate"), i.Element(ns + "remark")?.Value.Trim() ?? "")).Where(v => v.Length > 0).Distinct();

                var addresses = e.Elements(ns + "address").Select(a =>
                {
                    var vals = new List<string>();
                    LabelAppend(vals, "Street",   A(a, "street"));
                    LabelAppend(vals, "PO Box",   A(a, "poBox"));
                    LabelAppend(vals, "City",     A(a, "city"));
                    LabelAppend(vals, "Region",   A(a, "region"));
                    LabelAppend(vals, "Place",    A(a, "place"));
                    LabelAppend(vals, "Zip Code", A(a, "zipCode"));
                    LabelAppend(vals, "Country",  A(a, "countryDescription"));
                    return string.Join(", ", vals);
                }).Where(v => v.Length > 0).Distinct();

                var details = new List<string>();
                LabelAppend(details, "Gender",       string.Join(", ", genders));
                LabelAppend(details, "Function",     string.Join(" - ", functions));
                LabelAppend(details, "EU Reference", A(e, "euReferenceNumber"));
                LabelAppend(details, "UN Id",        A(e, "unitedNationId"));

                results.Add(new SdnFlatEntry
                {
                    ListType      = "EURO LIST",
                    Uid           = uid,
                    FullName      = names[0],
                    SdnType       = A(e.Element(ns + "subjectType") ?? e, "code") == "person" ? "INDIVIDUAL" : "ENTITY",
                    Program       = string.Join(", ", e.Elements(ns + "regulation").Select(r => A(r, "programme")).Where(v => v.Length > 0).Distinct()),
                    Title         = string.Join(", ", titles),
                    IdDetails     = string.Join("; \t\n", ids),
                    Alias         = string.Join(", ", names.Skip(1).Distinct().Where(n => n != names[0])),
                    DateOfBirth   = string.Join(",", dobs),
                    PlaceOfBirth  = string.Join("; \t\n", pobs),
                    Address       = string.Join("; \t\n", addresses),
                    Citizenship   = string.Join(", ", e.Elements(ns + "citizenship").Select(c => A(c, "countryDescription")).Where(v => v.Length > 0).Distinct()),
                    VesselDetails = string.Join(", ", details),
                    Remarks       = string.Join(" ", e.Elements(ns + "remark").Select(r => r.Value.Trim())),
                });
            }
            catch (Exception ex) { logger.LogError("EURO LIST - {uid}: {msg}", uid, ex.Message); }
        }
        return results;
    }

    private static string A(XElement e, string name) => e.Attribute(name)?.Value.Trim() ?? "";

    // Legacy EU format (version4/global.xml), kept for reference
    private static List<SdnFlatEntry> ParseEuroListLegacy(string xmlContent, ILogger logger)
    {
        var ds = LoadDataSet(xmlContent, logger);
        var results = new List<SdnFlatEntry>();

        if (!ds.Tables.Contains("ENTITY")) return results;

        var entryTable = ds.Tables["ENTITY"]!;
        for (int i = 0; i < entryTable.Rows.Count; i++)
        {
            var row = entryTable.Rows[i];
            string entityId = "-1", uid = "", fullName = "", sdnType = "", title = "";
            string program = "", idDetails = "", alias = "", dob = "", pob = "";
            string address = "", citizenship = "", details = "", remarks = "";

            try
            {
                entityId = Col(row, "entity_Id");
                uid      = Col(row, "Id");
                var typeRaw = Col(row, "Type");
                sdnType  = typeRaw.ToLower() == "p" ? "INDIVIDUAL" : "ENTITY";
                program  = Col(row, "programme");
                remarks  = Col(row, "remark");
            }
            catch (Exception ex) { logger.LogError("EURO LIST - {uid}: {msg}", uid, ex.Message); }

            // NAME table: first row = primary name, rest = aliases
            try
            {
                if (ds.Tables.Contains("NAME") && ds.Tables["NAME"]!.Columns.Contains("ENTITY_Id_0"))
                {
                    var nameRows = ds.Tables["NAME"]!.Select($"ENTITY_Id_0 = {entityId}");
                    var funcParts = new List<string>();
                    for (int j = 0; j < nameRows.Length; j++)
                    {
                        var nr = nameRows[j];
                        if (j == 0)
                        {
                            fullName = Col(nr, "WHOLENAME");
                            title    = Col(nr, "TITLE");
                            var gender = Col(nr, "GENDER");
                            var lang   = Col(nr, "LANGUAGE");
                            if (!string.IsNullOrEmpty(gender)) details = $"Gender : {gender}";
                            if (!string.IsNullOrEmpty(lang))   details = AppendDetail(details, $"Language : {lang}");
                        }
                        else
                        {
                            var aliasName = TitleCase(Col(nr, "WHOLENAME"));
                            if (!string.IsNullOrEmpty(aliasName))
                                alias = string.IsNullOrEmpty(alias) ? aliasName : alias + ", " + aliasName;
                            var t2 = Col(nr, "TITLE");
                            if (!string.IsNullOrEmpty(t2))
                                title = string.IsNullOrEmpty(title) ? t2 : title + ", " + t2;
                        }
                        var func = Col(nr, "FUNCTION");
                        if (!string.IsNullOrEmpty(func)) funcParts.Add(func);
                    }
                    if (funcParts.Count > 0)
                        details = AppendDetail(details, "Function : " + string.Join(" - ", funcParts));
                }
            }
            catch (Exception ex) { logger.LogError("EURO LIST NAME - {uid}: {msg}", uid, ex.Message); }

            // BIRTH table: DATE → DOB, PLACE/COUNTRY → POB
            try
            {
                if (ds.Tables.Contains("BIRTH") && ds.Tables["BIRTH"]!.Columns.Contains("ENTITY_Id_0"))
                {
                    var pobParts = new List<string>();
                    foreach (var br in ds.Tables["BIRTH"]!.Select($"ENTITY_Id_0 = {entityId}"))
                    {
                        var rawDate = Col(br, "DATE").Replace(" (approximative)", "");
                        var fmtDate = FormatDateStr(rawDate, "yyyy-MM-dd");
                        if (!string.IsNullOrEmpty(fmtDate))
                            dob = string.IsNullOrEmpty(dob) ? fmtDate : dob + "," + fmtDate;

                        var pobVals = new List<string>();
                        LabelAppend(pobVals, "Place",   Col(br, "PLACE"));
                        LabelAppend(pobVals, "Country", Col(br, "COUNTRY"));
                        if (pobVals.Count > 0) pobParts.Add(string.Join(", ", pobVals));
                    }
                    pob = string.Join("; \t\n", pobParts);
                }
            }
            catch (Exception ex) { logger.LogError("EURO LIST BIRTH - {uid}: {msg}", uid, ex.Message); }

            // CITIZEN → citizenship
            try
            {
                if (ds.Tables.Contains("CITIZEN") && ds.Tables["CITIZEN"]!.Columns.Contains("ENTITY_Id_0"))
                {
                    var parts = new List<string>();
                    foreach (var cr in ds.Tables["CITIZEN"]!.Select($"ENTITY_Id_0 = {entityId}"))
                        Append(parts, Col(cr, "COUNTRY"));
                    citizenship = string.Join(", ", parts);
                }
            }
            catch (Exception ex) { logger.LogError("EURO LIST CITIZEN - {uid}: {msg}", uid, ex.Message); }

            // PASSPORT → ID details
            try
            {
                if (ds.Tables.Contains("PASSPORT") && ds.Tables["PASSPORT"]!.Columns.Contains("ENTITY_Id_0"))
                {
                    var parts = new List<string>();
                    foreach (var pr in ds.Tables["PASSPORT"]!.Select($"ENTITY_Id_0 = {entityId}"))
                    {
                        var vals = new List<string>();
                        LabelAppend(vals, "Id",      Col(pr, "NUMBER"));
                        LabelAppend(vals, "Country", Col(pr, "COUNTRY"));
                        if (vals.Count > 0) parts.Add(string.Join(", ", vals));
                    }
                    idDetails = string.Join("; \t\n", parts);
                }
            }
            catch (Exception ex) { logger.LogError("EURO LIST PASSPORT - {uid}: {msg}", uid, ex.Message); }

            // ADDRESS
            try
            {
                if (ds.Tables.Contains("ADDRESS") && ds.Tables["ADDRESS"]!.Columns.Contains("ENTITY_Id_0"))
                {
                    var parts = new List<string>();
                    foreach (var ar in ds.Tables["ADDRESS"]!.Select($"ENTITY_Id_0 = {entityId}"))
                    {
                        var vals = new List<string>();
                        LabelAppend(vals, "Number",   Col(ar, "NUMBER"));
                        LabelAppend(vals, "Street",   Col(ar, "STREET"));
                        LabelAppend(vals, "City",     Col(ar, "CITY"));
                        LabelAppend(vals, "Country",  Col(ar, "COUNTRY"));
                        LabelAppend(vals, "Zip Code", Col(ar, "ZIP CODE"));
                        LabelAppend(vals, "Other",    Col(ar, "OTHER"));
                        if (vals.Count > 0) parts.Add(string.Join(", ", vals));
                    }
                    address = string.Join("; \t\n", parts);
                }
            }
            catch (Exception ex) { logger.LogError("EURO LIST ADDRESS - {uid}: {msg}", uid, ex.Message); }

            if (string.IsNullOrWhiteSpace(fullName)) continue;

            results.Add(new SdnFlatEntry
            {
                ListType      = "EURO LIST",
                Uid           = uid,
                FullName      = fullName,
                SdnType       = sdnType,
                Title         = title,
                Program       = program,
                IdDetails     = idDetails,
                Alias         = alias,
                DateOfBirth   = dob,
                PlaceOfBirth  = pob,
                Address       = address,
                Citizenship   = citizenship,
                VesselDetails = details,
                Remarks       = remarks,
            });
        }

        return results;
    }

    // ================================================================
    // UNITED NATIONS LIST
    // ================================================================
    public static List<SdnFlatEntry> ParseUnitedNation(string xmlContent, ILogger logger)
    {
        var ds = LoadDataSet(xmlContent, logger);
        var results = new List<SdnFlatEntry>();

        // --- INDIVIDUALS ---
        if (ds.Tables.Contains("INDIVIDUAL"))
        {
            foreach (DataRow row in ds.Tables["INDIVIDUAL"]!.Rows)
            {
                string indId = "-1", uid = "", fullName = "", program = "", remarks = "", details = "";
                string title = "", idDetails = "", alias = "", dob = "", pob = "", address = "";
                string nationality = "", citizenship = "";

                try
                {
                    indId   = Col(row, "INDIVIDUAL_Id");
                    uid     = Col(row, "DATAID");
                    fullName = Join(" ",
                        TitleCase(Col(row, "FIRST_NAME")),
                        TitleCase(Col(row, "SECOND_NAME")),
                        TitleCase(Col(row, "THIRD_NAME")),
                        TitleCase(Col(row, "FOURTH_NAME")));
                    program = Col(row, "UN_LIST_TYPE");
                    remarks = Col(row, "COMMENTS1");
                    var refNum  = Col(row, "REFERENCE_NUMBER");
                    var origScr = Col(row, "NAME_ORIGINAL_SCRIPT");
                    var gender  = Col(row, "GENDER");
                    if (!string.IsNullOrEmpty(refNum))  details = AppendDetail(details, $"Reference Number : {refNum}");
                    if (!string.IsNullOrEmpty(origScr)) details = AppendDetail(details, $"Name Original Script : {origScr}");
                    if (!string.IsNullOrEmpty(gender))  details = AppendDetail(details, $"Gender : {gender}");
                }
                catch (Exception ex) { logger.LogError("UN IND - {uid}: {msg}", uid, ex.Message); }

                try { title       = GetUnValue(ds, "TITLE",       "INDIVIDUAL_Id", indId, "TITLE_Id"); }
                catch (Exception ex) { logger.LogError("UN TITLE - {uid}: {msg}", uid, ex.Message); }

                try { nationality = GetUnValue(ds, "NATIONALITY", "INDIVIDUAL_Id", indId, "NATIONALITY_Id"); }
                catch (Exception ex) { logger.LogError("UN NAT - {uid}: {msg}", uid, ex.Message); }

                try
                {
                    var desig = GetUnValueLabeled(ds, "DESIGNATION", "INDIVIDUAL_Id", indId, "DESIGNATION_Id");
                    if (!string.IsNullOrEmpty(desig)) details = AppendDetail(details, desig);
                }
                catch (Exception ex) { logger.LogError("UN DESIG - {uid}: {msg}", uid, ex.Message); }

                // INDIVIDUAL_ALIAS
                try
                {
                    if (ds.Tables.Contains("INDIVIDUAL_ALIAS") &&
                        ds.Tables["INDIVIDUAL_ALIAS"]!.Columns.Contains("INDIVIDUAL_Id"))
                    {
                        var parts = new List<string>();
                        foreach (var r in ds.Tables["INDIVIDUAL_ALIAS"]!.Select($"INDIVIDUAL_Id = {indId}"))
                            Append(parts, TitleCase(Col(r, "ALIAS_NAME")));
                        alias = string.Join(", ", parts);
                    }
                }
                catch (Exception ex) { logger.LogError("UN ALIAS - {uid}: {msg}", uid, ex.Message); }

                // INDIVIDUAL_DATE_OF_BIRTH
                try
                {
                    if (ds.Tables.Contains("INDIVIDUAL_DATE_OF_BIRTH") &&
                        ds.Tables["INDIVIDUAL_DATE_OF_BIRTH"]!.Columns.Contains("INDIVIDUAL_Id"))
                    {
                        var parts = new List<string>();
                        foreach (var r in ds.Tables["INDIVIDUAL_DATE_OF_BIRTH"]!.Select($"INDIVIDUAL_Id = {indId}"))
                        {
                            var d = Col(r, "DATE");
                            var y = Col(r, "YEAR");
                            var val = !string.IsNullOrEmpty(d) ? FormatDateStr(d, "yyyy-MM-dd")
                                    : !string.IsNullOrEmpty(y) ? y : "";
                            Append(parts, val);
                        }
                        dob = string.Join(",", parts);
                    }
                }
                catch (Exception ex) { logger.LogError("UN DOB - {uid}: {msg}", uid, ex.Message); }

                // INDIVIDUAL_PLACE_OF_BIRTH
                try
                {
                    if (ds.Tables.Contains("INDIVIDUAL_PLACE_OF_BIRTH") &&
                        ds.Tables["INDIVIDUAL_PLACE_OF_BIRTH"]!.Columns.Contains("INDIVIDUAL_Id"))
                    {
                        var parts = new List<string>();
                        foreach (var r in ds.Tables["INDIVIDUAL_PLACE_OF_BIRTH"]!.Select($"INDIVIDUAL_Id = {indId}"))
                        {
                            var vals = new List<string>();
                            LabelAppend(vals, "City",     Col(r, "CITY"));
                            LabelAppend(vals, "State",    Col(r, "STATE_PROVINCE"));
                            LabelAppend(vals, "Country",  Col(r, "COUNTRY"));
                            if (vals.Count > 0) parts.Add(string.Join(", ", vals));
                        }
                        pob = string.Join("; \t\n", parts);
                    }
                }
                catch (Exception ex) { logger.LogError("UN POB - {uid}: {msg}", uid, ex.Message); }

                // INDIVIDUAL_ADDRESS
                try
                {
                    if (ds.Tables.Contains("INDIVIDUAL_ADDRESS") &&
                        ds.Tables["INDIVIDUAL_ADDRESS"]!.Columns.Contains("INDIVIDUAL_Id"))
                    {
                        var parts = new List<string>();
                        foreach (var r in ds.Tables["INDIVIDUAL_ADDRESS"]!.Select($"INDIVIDUAL_Id = {indId}"))
                        {
                            var vals = new List<string>();
                            LabelAppend(vals, "Street",  Col(r, "STREET"));
                            LabelAppend(vals, "City",    Col(r, "CITY"));
                            LabelAppend(vals, "State",   Col(r, "STATE_PROVINCE"));
                            LabelAppend(vals, "Zip",     Col(r, "ZIP_CODE"));
                            LabelAppend(vals, "Country", Col(r, "COUNTRY"));
                            if (vals.Count > 0) parts.Add(string.Join(", ", vals));
                        }
                        address = string.Join("; \t\n", parts);
                    }
                }
                catch (Exception ex) { logger.LogError("UN ADDR - {uid}: {msg}", uid, ex.Message); }

                // INDIVIDUAL_DOCUMENT → ID details
                try
                {
                    if (ds.Tables.Contains("INDIVIDUAL_DOCUMENT") &&
                        ds.Tables["INDIVIDUAL_DOCUMENT"]!.Columns.Contains("INDIVIDUAL_Id"))
                    {
                        var parts = new List<string>();
                        foreach (var r in ds.Tables["INDIVIDUAL_DOCUMENT"]!.Select($"INDIVIDUAL_Id = {indId}"))
                        {
                            var vals = new List<string>();
                            LabelAppend(vals, "Type",    Col(r, "TYPE_OF_DOCUMENT"));
                            LabelAppend(vals, "Number",  Col(r, "NUMBER"));
                            LabelAppend(vals, "Country", Col(r, "ISSUING_COUNTRY"));
                            LabelAppend(vals, "Issued",  Col(r, "DATE_OF_ISSUE"));
                            LabelAppend(vals, "Expiry",  Col(r, "EXPIRY_DATE"));
                            if (vals.Count > 0) parts.Add(string.Join(", ", vals));
                        }
                        idDetails = string.Join("; \t\n", parts);
                    }
                }
                catch (Exception ex) { logger.LogError("UN DOC - {uid}: {msg}", uid, ex.Message); }

                if (string.IsNullOrWhiteSpace(fullName)) continue;

                results.Add(new SdnFlatEntry
                {
                    ListType      = "UNITED NATION",
                    Uid           = uid,
                    FullName      = fullName,
                    SdnType       = "INDIVIDUAL",
                    Program       = program,
                    Title         = title,
                    IdDetails     = idDetails,
                    Alias         = alias,
                    DateOfBirth   = dob,
                    PlaceOfBirth  = pob,
                    Address       = address,
                    Nationality   = nationality,
                    Citizenship   = citizenship,
                    VesselDetails = details,
                    Remarks       = remarks,
                });
            }
        }

        // --- ENTITIES ---
        if (ds.Tables.Contains("ENTITY"))
        {
            foreach (DataRow row in ds.Tables["ENTITY"]!.Rows)
            {
                string entId = "-1", uid = "", fullName = "", program = "", remarks = "";
                string alias = "", address = "";

                try
                {
                    entId    = Col(row, "ENTITY_Id");
                    uid      = Col(row, "DATAID");
                    fullName = TitleCase(Col(row, "FIRST_NAME"));
                    program  = Col(row, "UN_LIST_TYPE");
                    remarks  = Col(row, "COMMENTS1");
                }
                catch (Exception ex) { logger.LogError("UN ENTITY - {uid}: {msg}", uid, ex.Message); }

                try
                {
                    if (ds.Tables.Contains("ENTITY_ALIAS") &&
                        ds.Tables["ENTITY_ALIAS"]!.Columns.Contains("ENTITY_Id"))
                    {
                        var parts = new List<string>();
                        foreach (var r in ds.Tables["ENTITY_ALIAS"]!.Select($"ENTITY_Id = {entId}"))
                            Append(parts, TitleCase(Col(r, "ALIAS_NAME")));
                        alias = string.Join(", ", parts);
                    }
                }
                catch (Exception ex) { logger.LogError("UN ENTITY ALIAS - {uid}: {msg}", uid, ex.Message); }

                try
                {
                    if (ds.Tables.Contains("ENTITY_ADDRESS") &&
                        ds.Tables["ENTITY_ADDRESS"]!.Columns.Contains("ENTITY_Id"))
                    {
                        var parts = new List<string>();
                        foreach (var r in ds.Tables["ENTITY_ADDRESS"]!.Select($"ENTITY_Id = {entId}"))
                        {
                            var vals = new List<string>();
                            LabelAppend(vals, "Street",  Col(r, "STREET"));
                            LabelAppend(vals, "City",    Col(r, "CITY"));
                            LabelAppend(vals, "Country", Col(r, "COUNTRY"));
                            if (vals.Count > 0) parts.Add(string.Join(", ", vals));
                        }
                        address = string.Join("; \t\n", parts);
                    }
                }
                catch (Exception ex) { logger.LogError("UN ENTITY ADDR - {uid}: {msg}", uid, ex.Message); }

                if (string.IsNullOrWhiteSpace(fullName)) continue;

                results.Add(new SdnFlatEntry
                {
                    ListType = "UNITED NATION",
                    Uid      = uid,
                    FullName = fullName,
                    SdnType  = "ENTITY",
                    Program  = program,
                    Alias    = alias,
                    Address  = address,
                    Remarks  = remarks,
                });
            }
        }

        return results;
    }

    // ================================================================
    // UK SANCTIONS LIST (FCDO)
    // ================================================================
    public static List<SdnFlatEntry> ParseUkList(string xmlContent, ILogger logger)
    {
        var results = new List<SdnFlatEntry>();
        XDocument xDoc;
        try { xDoc = XDocument.Parse(xmlContent); }
        catch (Exception ex) { logger.LogError(ex, "UK LIST parse failed"); return results; }

        foreach (var d in xDoc.Root?.Elements("Designation") ?? [])
        {
            var uid = X(d, "UniqueID");
            try
            {
                string fullName = "";
                var aliases = new List<string>();
                foreach (var n in d.Element("Names")?.Elements("Name") ?? [])
                {
                    var name = Join(" ", X(n, "Name1"), X(n, "Name2"), X(n, "Name3"),
                                         X(n, "Name4"), X(n, "Name5"), X(n, "Name6"));
                    if (string.IsNullOrEmpty(name)) continue;
                    if (string.IsNullOrEmpty(fullName) && X(n, "NameType").Equals("Primary Name", StringComparison.OrdinalIgnoreCase))
                        fullName = TitleCase(name);
                    else
                        Append(aliases, TitleCase(name));
                }
                if (string.IsNullOrWhiteSpace(fullName)) continue;

                var addresses = (d.Element("Addresses")?.Elements("Address") ?? []).Select(a =>
                {
                    var vals = new List<string>();
                    var lines = Join(", ", X(a, "AddressLine1"), X(a, "AddressLine2"), X(a, "AddressLine3"),
                                           X(a, "AddressLine4"), X(a, "AddressLine5"), X(a, "AddressLine6"));
                    LabelAppend(vals, "Address",     lines);
                    LabelAppend(vals, "Postal Code", X(a, "AddressPostalCode"));
                    LabelAppend(vals, "Country",     X(a, "AddressCountry"));
                    return string.Join(", ", vals);
                }).Where(s => s.Length > 0);

                var ind = d.Element("IndividualDetails")?.Element("Individual");
                var details = new List<string>();
                string dob = "", pob = "", nationality = "", idDetails = "";
                if (ind != null)
                {
                    dob = string.Join(",", XList(ind, "DOBs", "DOB").Select(v => v.Replace("dd/mm/", "").Replace("dd/", "")));
                    nationality = string.Join(", ", XList(ind, "Nationalities", "Nationality"));
                    pob = string.Join("; \t\n", (ind.Element("BirthDetails")?.Elements("Location") ?? []).Select(l =>
                    {
                        var vals = new List<string>();
                        LabelAppend(vals, "Town",    X(l, "TownOfBirth"));
                        LabelAppend(vals, "Country", X(l, "CountryOfBirth"));
                        return string.Join(", ", vals);
                    }).Where(s => s.Length > 0));

                    var ids = new List<string>();
                    foreach (var p in ind.Element("PassportDetails")?.Elements("Passport") ?? [])
                        Append(ids, Join(" - ", "Passport", X(p, "PassportNumber"), X(p, "PassportAdditionalInformation")));
                    foreach (var p in ind.Element("NationalIdentifierDetails")?.Elements("NationalIdentifier") ?? [])
                        Append(ids, Join(" - ", "National Id", X(p, "NationalIdentifierNumber"), X(p, "NationalIdentifierAdditionalInformation")));
                    idDetails = string.Join("; \t\n", ids.Distinct());

                    LabelAppend(details, "Gender",   string.Join(", ", XList(ind, "Genders", "Gender")));
                    LabelAppend(details, "Position", string.Join(" - ", XList(ind, "Positions", "Position")));
                }

                var ship = d.Element("ShipDetails")?.Element("Ship");
                if (ship != null)
                {
                    LabelAppend(details, "IMO Number",   string.Join(", ", XList(ship, "IMONumbers", "IMONumber")));
                    LabelAppend(details, "Vessel Type",  string.Join(", ", XList(ship, "TypeOfShipDetails", "TypeOfShip")));
                    LabelAppend(details, "Vessel Flag",  string.Join(", ", XList(ship, "CurrentBelievedFlagOfShips", "CurrentBelievedFlagOfShip")));
                    LabelAppend(details, "Tonnage",      string.Join(", ", XList(ship, "TonnageOfShipDetails", "TonnageOfShip")));
                    LabelAppend(details, "Vessel Owner", string.Join(", ", XList(ship, "CurrentOwnerOperators", "CurrentOwnerOperator")));
                }

                results.Add(new SdnFlatEntry
                {
                    ListType      = "UK LIST",
                    Uid           = uid,
                    FullName      = fullName,
                    SdnType       = X(d, "IndividualEntityShip").ToUpper(),
                    Program       = X(d, "RegimeName"),
                    Title         = string.Join(", ", XList(d, "Titles", "Title")),
                    IdDetails     = idDetails,
                    Alias         = string.Join(", ", aliases.Distinct()),
                    DateOfBirth   = dob,
                    PlaceOfBirth  = pob,
                    Address       = string.Join("; \t\n", addresses),
                    Nationality   = nationality,
                    VesselDetails = string.Join(", ", details),
                    Remarks       = X(d, "OtherInformation"),
                });
            }
            catch (Exception ex) { logger.LogError("UK LIST - {uid}: {msg}", uid, ex.Message); }
        }
        return results;
    }

    private static string X(XElement e, string name) => e.Element(name)?.Value.Trim() ?? "";

    private static IEnumerable<string> XList(XElement e, string listName, string itemName) =>
        (e.Element(listName)?.Elements(itemName) ?? []).Select(i => i.Value.Trim()).Where(v => v.Length > 0);

    // ================================================================
    // Shared SDN format (OFAC + CONSOLIDATED)
    // ================================================================
    private static List<SdnFlatEntry> ParseSdnFormat(string xmlContent, string listType, ILogger logger)
    {
        var ds = LoadDataSet(xmlContent, logger);
        var results = new List<SdnFlatEntry>();
        if (!ds.Tables.Contains("sdnEntry"))
        {
            logger.LogWarning("[{List}] sdnEntry table not found", listType);
            return results;
        }

        foreach (DataRow row in ds.Tables["sdnEntry"]!.Rows)
        {
            string entityId = "-1", uid = "", fullName = "", sdnType = "", title = "", remarks = "";
            string program = "", idDetails = "", alias = "", dob = "", pob = "", address = "";
            string nationality = "", citizenship = "", vesselDetails = "";

            try
            {
                entityId = Col(row, "sdnEntry_Id");
                uid      = Col(row, "uid");
                var fn   = TitleCase(Col(row, "firstName"));
                var ln   = TitleCase(Col(row, "lastName"));
                fullName = Join(" ", fn, ln);
                sdnType  = Col(row, "sdnType");
                title    = Col(row, "title");
                remarks  = Col(row, "remarks");
            }
            catch (Exception ex) { logger.LogError("{List} - {uid}: {msg}", listType, uid, ex.Message); }

            try { program       = GetPrograms(ds, entityId); }
            catch (Exception ex) { logger.LogError("{List} prog - {uid}: {msg}", listType, uid, ex.Message); }
            try { idDetails     = GetIdDetails(ds, entityId); }
            catch (Exception ex) { logger.LogError("{List} ids - {uid}: {msg}", listType, uid, ex.Message); }
            try { alias         = GetAliases(ds, entityId); }
            catch (Exception ex) { logger.LogError("{List} aka - {uid}: {msg}", listType, uid, ex.Message); }
            try { dob           = GetDateOfBirths(ds, entityId); }
            catch (Exception ex) { logger.LogError("{List} dob - {uid}: {msg}", listType, uid, ex.Message); }
            try { pob           = GetPlaceOfBirths(ds, entityId); }
            catch (Exception ex) { logger.LogError("{List} pob - {uid}: {msg}", listType, uid, ex.Message); }
            try { address       = GetAddresses(ds, entityId); }
            catch (Exception ex) { logger.LogError("{List} addr - {uid}: {msg}", listType, uid, ex.Message); }
            try { nationality   = GetNationalities(ds, entityId); }
            catch (Exception ex) { logger.LogError("{List} nat - {uid}: {msg}", listType, uid, ex.Message); }
            try { citizenship   = GetCitizenships(ds, entityId); }
            catch (Exception ex) { logger.LogError("{List} cit - {uid}: {msg}", listType, uid, ex.Message); }
            try { vesselDetails = GetVesselDetails(ds, entityId); }
            catch (Exception ex) { logger.LogError("{List} vessel - {uid}: {msg}", listType, uid, ex.Message); }

            if (string.IsNullOrWhiteSpace(fullName)) continue;

            results.Add(new SdnFlatEntry
            {
                ListType      = listType,
                Uid           = uid,
                FullName      = fullName,
                SdnType       = sdnType,
                Title         = title,
                Remarks       = remarks,
                Program       = program,
                IdDetails     = idDetails,
                Alias         = alias,
                DateOfBirth   = dob,
                PlaceOfBirth  = pob,
                Address       = address,
                Nationality   = nationality,
                Citizenship   = citizenship,
                VesselDetails = vesselDetails,
            });
        }
        return results;
    }

    // ================================================================
    // SDN section parsers
    // ================================================================
    private static string GetPrograms(DataSet ds, string entityId)
    {
        var parts = new List<string>();
        var listId = GetChildId(ds, "programList", "sdnEntry_Id", entityId, "programList_Id");
        if (listId == null) return "";
        foreach (var r in SelectRows(ds, "program", "programList_Id", listId))
            Append(parts, Col(r, "program_Text"));
        return string.Join(", ", parts);
    }

    private static string GetIdDetails(DataSet ds, string entityId)
    {
        var parts = new List<string>();
        var listId = GetChildId(ds, "idList", "sdnEntry_Id", entityId, "idList_Id");
        if (listId == null) return "";
        foreach (var r in SelectRows(ds, "id", "idList_Id", listId))
        {
            var vals = new List<string>();
            Append(vals, Col(r, "idType"));
            Append(vals, Col(r, "idNumber"));
            Append(vals, Col(r, "idCountry"));
            Append(vals, FormatDate(r, "issueDate"));
            Append(vals, FormatDate(r, "expirationDate"));
            if (vals.Count > 0) parts.Add(string.Join(" - ", vals));
        }
        return string.Join("; \t\n", parts);
    }

    private static string GetAliases(DataSet ds, string entityId)
    {
        var parts = new List<string>();
        var listId = GetChildId(ds, "akaList", "sdnEntry_Id", entityId, "akaList_Id");
        if (listId == null) return "";
        foreach (var r in SelectRows(ds, "aka", "akaList_Id", listId))
            Append(parts, Join(" ", TitleCase(Col(r, "firstName")), TitleCase(Col(r, "lastName"))));
        return string.Join(", ", parts);
    }

    private static string GetDateOfBirths(DataSet ds, string entityId)
    {
        var parts = new List<string>();
        var listId = GetChildId(ds, "dateOfBirthList", "sdnEntry_Id", entityId, "dateOfBirthList_Id");
        if (listId == null) return "";
        foreach (var r in SelectRows(ds, "dateOfBirthItem", "dateOfBirthList_Id", listId))
            Append(parts, FormatDate(r, "dateOfBirth"));
        return string.Join(",", parts);
    }

    private static string GetPlaceOfBirths(DataSet ds, string entityId)
    {
        var parts = new List<string>();
        var listId = GetChildId(ds, "placeOfBirthList", "sdnEntry_Id", entityId, "placeOfBirthList_Id");
        if (listId == null) return "";
        foreach (var r in SelectRows(ds, "placeOfBirthItem", "placeOfBirthList_Id", listId))
            Append(parts, Col(r, "placeOfBirth"));
        return string.Join(", ", parts);
    }

    private static string GetAddresses(DataSet ds, string entityId)
    {
        var parts = new List<string>();
        var listId = GetChildId(ds, "addressList", "sdnEntry_Id", entityId, "addressList_Id");
        if (listId == null) return "";
        foreach (var r in SelectRows(ds, "address", "addressList_Id", listId))
        {
            var vals = new List<string>();
            LabelAppend(vals, "Address1",       Col(r, "address1"));
            LabelAppend(vals, "Address2",       Col(r, "address2"));
            LabelAppend(vals, "Address3",       Col(r, "address3"));
            LabelAppend(vals, "City",           Col(r, "city"));
            LabelAppend(vals, "State/Province", Col(r, "stateOrProvince"));
            LabelAppend(vals, "Country",        Col(r, "country"));
            LabelAppend(vals, "Postal Code",    Col(r, "postalCode"));
            if (vals.Count > 0) parts.Add(string.Join(", ", vals));
        }
        return string.Join("; \t\n", parts);
    }

    private static string GetNationalities(DataSet ds, string entityId)
    {
        var parts = new List<string>();
        var listId = GetChildId(ds, "NationalityList", "sdnEntry_Id", entityId, "NationalityList_Id");
        if (listId == null) return "";
        foreach (var r in SelectRows(ds, "NationalityItem", "NationalityList_Id", listId))
        {
            var val = Col(r, "Nationality");
            if (string.IsNullOrEmpty(val)) val = Col(r, "country");
            Append(parts, val);
        }
        return string.Join(", ", parts);
    }

    private static string GetCitizenships(DataSet ds, string entityId)
    {
        var parts = new List<string>();
        var listId = GetChildId(ds, "citizenshipList", "sdnEntry_Id", entityId, "citizenshipList_Id");
        if (listId == null) return "";
        foreach (var r in SelectRows(ds, "citizenshipItem", "citizenshipList_Id", listId))
        {
            var val = Col(r, "citizenship");
            if (string.IsNullOrEmpty(val)) val = Col(r, "country");
            Append(parts, val);
        }
        return string.Join(", ", parts);
    }

    private static string GetVesselDetails(DataSet ds, string entityId)
    {
        var parts = new List<string>();
        if (!ds.Tables.Contains("vesselInfo")) return "";
        foreach (var r in SelectRows(ds, "vesselInfo", "sdnEntry_Id", entityId))
        {
            var vals = new List<string>();
            LabelAppend(vals, "Call Sign",                Col(r, "callsign"));
            LabelAppend(vals, "Vessel Type",              Col(r, "vesseltype"));
            LabelAppend(vals, "Vessel Flag",              Col(r, "vesselflag"));
            LabelAppend(vals, "Tonnage",                  Col(r, "tonnage"));
            LabelAppend(vals, "Vessel Owner",             Col(r, "vesselowner"));
            LabelAppend(vals, "Gross Registered Tonnage", Col(r, "grossregisteredtonnage"));
            if (vals.Count > 0) parts.Add(string.Join(", ", vals));
        }
        return string.Join("\t\n", parts);
    }

    // UN VALUE table helper (TITLE, NATIONALITY, DESIGNATION)
    private static string GetUnValue(DataSet ds, string parentTable, string parentCol, string parentVal, string parentIdCol)
    {
        var parts = new List<string>();
        var listId = GetChildId(ds, parentTable, parentCol, parentVal, parentIdCol);
        if (listId == null) return "";
        if (!ds.Tables.Contains("VALUE")) return "";
        foreach (var r in SelectRows(ds, "VALUE", parentIdCol, listId))
            Append(parts, Col(r, "VALUE_Text"));
        return string.Join(", ", parts);
    }

    private static string GetUnValueLabeled(DataSet ds, string parentTable, string parentCol, string parentVal, string parentIdCol)
    {
        var parts = new List<string>();
        var listId = GetChildId(ds, parentTable, parentCol, parentVal, parentIdCol);
        if (listId == null) return "";
        if (!ds.Tables.Contains("VALUE")) return "";
        int j = 0;
        foreach (var r in SelectRows(ds, "VALUE", parentIdCol, listId))
        {
            var val = Col(r, "VALUE_Text");
            if (!string.IsNullOrEmpty(val))
                parts.Add($"Designation{++j} : {val}");
        }
        return string.Join(", ", parts);
    }

    // ================================================================
    // Shared helpers
    // ================================================================
    private static DataSet LoadDataSet(string xmlContent, ILogger logger)
    {
        var ds = new DataSet();
        try
        {
            var xDoc = XDocument.Parse(xmlContent);
            using var reader = xDoc.CreateReader();
            ds.ReadXml(reader);
            foreach (DataTable t in ds.Tables)
                logger.LogInformation("Table: {Name} | Rows: {Count}", t.TableName, t.Rows.Count);
        }
        catch (Exception ex) { logger.LogError(ex, "DataSet.ReadXml failed"); }
        return ds;
    }

    private static string? GetChildId(DataSet ds, string table, string parentCol, string parentVal, string idCol)
    {
        if (!ds.Tables.Contains(table)) return null;
        var t = ds.Tables[table]!;
        if (!t.Columns.Contains(parentCol) || !t.Columns.Contains(idCol)) return null;
        var rows = t.Select($"{parentCol} = {parentVal}");
        return rows.Length > 0 ? rows[0][idCol]?.ToString() : null;
    }

    private static DataRow[] SelectRows(DataSet ds, string table, string filterCol, string filterVal)
    {
        if (!ds.Tables.Contains(table)) return [];
        var t = ds.Tables[table]!;
        if (!t.Columns.Contains(filterCol)) return [];
        return t.Select($"{filterCol} = {filterVal}");
    }

    private static string Col(DataRow row, string col)
    {
        if (!row.Table.Columns.Contains(col)) return "";
        return row[col]?.ToString()?.Trim() ?? "";
    }

    private static string FormatDate(DataRow row, string col)
    {
        var raw = Col(row, col);
        return FormatDateStr(raw, null);
    }

    private static string FormatDateStr(string raw, string? inputFormat)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        if (DateTime.TryParse(raw, out var dt)) return dt.ToString("dd MMM yyyy");
        return raw;
    }

    private static string TitleCase(string s) =>
        string.IsNullOrEmpty(s) ? s : CultureInfo.CurrentCulture.TextInfo.ToTitleCase(s.ToLower());

    private static string Join(string sep, params string[] parts) =>
        string.Join(sep, parts.Where(p => !string.IsNullOrEmpty(p)));

    private static string AppendDetail(string existing, string addition) =>
        string.IsNullOrEmpty(existing) ? addition : existing + ", " + addition;

    private static void Append(List<string> list, string? val)
    {
        if (!string.IsNullOrWhiteSpace(val)) list.Add(val);
    }

    private static void LabelAppend(List<string> list, string label, string? val)
    {
        if (!string.IsNullOrWhiteSpace(val)) list.Add($"{label} : {val}");
    }
}
