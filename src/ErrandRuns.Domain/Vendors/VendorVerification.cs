using ErrandRuns.Domain.Common;

namespace ErrandRuns.Domain.Vendors;

public enum VendorVerificationStatus { Pending, Approved, Rejected }

public sealed class VendorVerification
{
    private VendorVerification() { }

    public VendorVerification(Guid vendorId) => VendorId = vendorId;

    public Guid VendorId { get; private set; }
    public Guid SubmissionId { get; private set; }
    public VendorVerificationStatus Status { get; private set; }
    public string LegalBusinessName { get; private set; } = "";
    public string RegistrationNumber { get; private set; } = "";
    public byte[] Document { get; private set; } = [];
    public string DocumentContentType { get; private set; } = "";
    public DateTimeOffset SubmittedAt { get; private set; }
    public DateTimeOffset? ReviewedAt { get; private set; }
    public string? ReviewReason { get; private set; }
    public Guid Revision { get; private set; }

    public void Submit(string legalBusinessName, string registrationNumber, byte[] document,
        string documentContentType, DateTimeOffset now)
    {
        if (SubmissionId != Guid.Empty && Status != VendorVerificationStatus.Rejected)
            throw new DomainException("A pending or approved submission cannot be replaced.");

        SubmissionId = Revision = Guid.NewGuid();
        Status = VendorVerificationStatus.Pending;
        LegalBusinessName = legalBusinessName;
        RegistrationNumber = registrationNumber;
        Document = document;
        DocumentContentType = documentContentType;
        SubmittedAt = now;
        ReviewedAt = null;
        ReviewReason = null;
    }

    public void Review(Guid submissionId, bool approved, string reason, DateTimeOffset now)
    {
        if (SubmissionId != submissionId || Status != VendorVerificationStatus.Pending)
            throw new DomainException("This submission is no longer pending. Refresh the verification details.");

        Status = approved ? VendorVerificationStatus.Approved : VendorVerificationStatus.Rejected;
        ReviewedAt = now;
        ReviewReason = reason;
        Revision = Guid.NewGuid();
    }
}
