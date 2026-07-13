using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SoulPilates.Core.DTOs;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Interfaces;
using System.Linq;
using System.Threading.Tasks;

namespace SoulPilates.API.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize(Roles = "Admin,Receptionist")]
public class ClientController : ControllerBase
{
    private readonly IClientService _clientService;

    public ClientController(IClientService clientService)
    {
        _clientService = clientService;
    }

    [HttpGet]
    public async Task<IActionResult> GetAll([FromQuery] string? search)
    {
        var clients = await _clientService.SearchClientsAsync(search ?? "");
        var dtos = clients.Select(c => new ClientDto
        {
            id = c.Id,
            name = c.FullName,
            email = c.Email,
            phone = c.PhoneNumber,
            phoneCountryCode = c.PhoneCountryCode,
            preferredContactPlatform = c.ContactPlatform,
            country = c.CountryOfOrigin,
            notes = c.InternalNotes,
            medicalHistory = c.MedicalHistory,
            tags = c.Tags,
            partnerCode = c.ReferredByPartnerId,
            dateOfBirth = c.DateOfBirth,
            createdAt = c.CreatedAt,
            firstVisitDate = c.FirstVisitDate,
            lifetimeValue = c.LifetimeValue,
        });
        return Ok(dtos);
    }

    [HttpGet("{id}")]
    public async Task<IActionResult> GetById(string id)
    {
        var c = await _clientService.GetClientByIdAsync(id);
        if (c == null) return NotFound();
        var dto = new ClientDto
        {
            id = c.Id,
            name = c.FullName,
            email = c.Email,
            phone = c.PhoneNumber,
            phoneCountryCode = c.PhoneCountryCode,
            preferredContactPlatform = c.ContactPlatform,
            country = c.CountryOfOrigin,
            notes = c.InternalNotes,
            medicalHistory = c.MedicalHistory,
            tags = c.Tags,
            partnerCode = c.ReferredByPartnerId,
            dateOfBirth = c.DateOfBirth,
            createdAt = c.CreatedAt,
            firstVisitDate = c.FirstVisitDate,
            lifetimeValue = c.LifetimeValue,
        };
        return Ok(dto);
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] ClientDto dto)
    {
        var client = new Client
        {
            FullName = dto.name,
            Email = dto.email,
            PhoneNumber = dto.phone,
            PhoneCountryCode = dto.phoneCountryCode,
            ContactPlatform = dto.preferredContactPlatform ?? "NONE",
            CountryOfOrigin = dto.country ?? "Vietnam",
            InternalNotes = dto.notes,
            MedicalHistory = dto.medicalHistory,
            Tags = dto.tags ?? new(),
            DateOfBirth = dto.dateOfBirth,
            // Normalise empty / whitespace partner id to null — the Mongo
            // serializer treats this field as an ObjectId and an empty
            // string would otherwise throw a BsonSerializationException
            // at insert-time ("'' is not a valid 24 digit hex string").
            ReferredByPartnerId = NormalisePartnerId(dto.partnerCode),
            // Lifecycle metrics are read-only over the wire; the importer
            // and downstream aggregators are the only writers. We
            // deliberately do not honour these on inbound bodies so an
            // operator can't accidentally overwrite computed stats.
        };
        var created = await _clientService.CreateClientAsync(client);
        dto.id = created.Id;
        return Ok(dto);
    }

    [HttpPut("{id}")]
    public async Task<IActionResult> Update(string id, [FromBody] ClientDto dto)
    {
        // Preserve server-managed lifecycle metrics across PUT — the
        // inbound DTO doesn't carry authoritative FirstVisitDate /
        // LifetimeValue and a naive overwrite would zero them.
        var existing = await _clientService.GetClientByIdAsync(id);
        if (existing == null) return NotFound();

        var client = new Client
        {
            Id = id,
            FullName = dto.name,
            Email = dto.email,
            PhoneNumber = dto.phone,
            PhoneCountryCode = dto.phoneCountryCode,
            ContactPlatform = dto.preferredContactPlatform ?? "NONE",
            CountryOfOrigin = dto.country ?? "Vietnam",
            InternalNotes = dto.notes,
            MedicalHistory = dto.medicalHistory,
            Tags = dto.tags ?? new(),
            DateOfBirth = dto.dateOfBirth,
            // Mirrors Create() — see normalisation comment above.
            ReferredByPartnerId = NormalisePartnerId(dto.partnerCode),
            // Carry lifecycle metrics forward from the existing document
            // so client-managed edits don't clobber server-computed state.
            FirstVisitDate = existing.FirstVisitDate,
            LifetimeValue = existing.LifetimeValue,
            CreatedAt = existing.CreatedAt,
        };
        await _clientService.UpdateClientAsync(id, client);
        return Ok();
    }

    /// <summary>
    /// Coerces an inbound partner-id string into a value safe for the Mongo
    /// <c>ObjectId</c> serializer:
    /// <list type="bullet">
    ///   <item><c>null</c>, empty, or whitespace → <c>null</c> (unlinked).</item>
    ///   <item>Any non-blank value is passed through verbatim. If the caller
    ///   sends a non-ObjectId string the serializer will still reject it at
    ///   insert time — we don't try to repair garbage here, only the
    ///   universally-common "empty form field" case.</item>
    /// </list>
    /// </summary>
    private static string? NormalisePartnerId(string? raw)
        => string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();
}
