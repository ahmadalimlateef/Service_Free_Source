namespace OFACSdnService.Models;

public class EnforcementEntry
{
    public string Source      { get; set; } = "";
    public string EntityName  { get; set; } = "";
    public string ActionDate  { get; set; } = "";
    public string Category    { get; set; } = "";
    public string Details     { get; set; } = "";
    public string ActionType  { get; set; } = "";
}

// Matches TBL_UAELOCALLIST columns
public class UaeLocalEntry
{
    public string Category          { get; set; } = "";
    public string Nationality       { get; set; } = "";
    public string FamilyNameArabic  { get; set; } = "";
    public string FamilyNameEnglish { get; set; } = "";
    public string FullNameArabic    { get; set; } = "";
    public string FullNameEnglish   { get; set; } = "";
    public string DOB               { get; set; } = "";
    public string PlaceofBirth      { get; set; } = "";
    public string ListedName        { get; set; } = "";
    public string Street            { get; set; } = "";
    public string City              { get; set; } = "";
    public string Country           { get; set; } = "";
    public string IDType            { get; set; } = "";
    public string IDNumber          { get; set; } = "";
    public string PlaceofIssue      { get; set; } = "";
    public string DateofIssue       { get; set; } = "";
    public string ExpiryDate        { get; set; } = "";
    public string OtherInformation  { get; set; } = "";
}
