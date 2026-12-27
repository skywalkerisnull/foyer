using Microsoft.EntityFrameworkCore;
using Feeding.Data;
using Feeding.Models;

namespace Feeding.Services;

public class PumpSessionService
{
    private readonly FeedingContext _context;
    private readonly ILogger<PumpSessionService> _logger;

    public PumpSessionService(FeedingContext context, ILogger<PumpSessionService> logger)
    {
        _context = context;
        _logger = logger;
    }

    public async Task<PumpSession> StartNewSessionAsync()
    {
        try
        {
            var session = new PumpSession
            {
                StartTime = DateTime.UtcNow,
                Status = PumpSessionStatus.Active,
                CreatedAt = DateTime.UtcNow
            };

            _context.PumpSessions.Add(session);
            await _context.SaveChangesAsync();

            _logger.LogInformation("Started new pump session with ID {SessionId}", session.Id);
            return session;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error starting new pump session");
            throw;
        }
    }

    public async Task<PumpSession?> GetActiveSessionAsync()
    {
        try
        {
            return await _context.PumpSessions
                .Include(s => s.Segments)
                .Where(s => s.Status == PumpSessionStatus.Active || s.Status == PumpSessionStatus.Paused)
                .OrderByDescending(s => s.StartTime)
                .FirstOrDefaultAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting active pump session");
            throw;
        }
    }

    public async Task<PumpSession?> GetSessionByIdAsync(int sessionId)
    {
        try
        {
            return await _context.PumpSessions
                .Include(s => s.Segments)
                .FirstOrDefaultAsync(s => s.Id == sessionId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting pump session {SessionId}", sessionId);
            throw;
        }
    }

    public async Task<PumpSessionSegment> StartSegmentAsync(int sessionId, PumpBreast breast)
    {
        try
        {
            var session = await GetSessionByIdAsync(sessionId);
            if (session == null)
                throw new ArgumentException("Session not found", nameof(sessionId));

            var segment = new PumpSessionSegment
            {
                PumpSessionId = sessionId,
                StartTime = DateTime.UtcNow,
                Breast = breast
            };

            _context.PumpSessionSegments.Add(segment);
            
            // Update session status to active
            session.Status = PumpSessionStatus.Active;
            session.UpdatedAt = DateTime.UtcNow;
            
            await _context.SaveChangesAsync();

            _logger.LogInformation("Started new segment for session {SessionId}, breast: {Breast}", sessionId, breast);
            return segment;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error starting segment for session {SessionId}", sessionId);
            throw;
        }
    }

    public async Task EndSegmentAsync(int segmentId)
    {
        try
        {
            var segment = await _context.PumpSessionSegments.FindAsync(segmentId);
            if (segment == null)
                throw new ArgumentException("Segment not found", nameof(segmentId));

            segment.EndTime = DateTime.UtcNow;
            segment.DurationMinutes = (int)(segment.EndTime.Value - segment.StartTime).TotalMinutes;

            await _context.SaveChangesAsync();

            _logger.LogInformation("Ended segment {SegmentId}, duration: {Duration} minutes", segmentId, segment.DurationMinutes);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error ending segment {SegmentId}", segmentId);
            throw;
        }
    }

    public async Task PauseSessionAsync(int sessionId)
    {
        try
        {
            var session = await GetSessionByIdAsync(sessionId);
            if (session == null)
                throw new ArgumentException("Session not found", nameof(sessionId));

            // End any active segments
            var activeSegments = session.Segments.Where(s => !s.EndTime.HasValue).ToList();
            foreach (var segment in activeSegments)
            {
                segment.EndTime = DateTime.UtcNow;
                segment.DurationMinutes = (int)(segment.EndTime.Value - segment.StartTime).TotalMinutes;
            }

            session.Status = PumpSessionStatus.Paused;
            session.UpdatedAt = DateTime.UtcNow;

            await _context.SaveChangesAsync();

            _logger.LogInformation("Paused session {SessionId}", sessionId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error pausing session {SessionId}", sessionId);
            throw;
        }
    }

    public async Task CompleteSessionAsync(int sessionId, decimal? leftBreastVolume, decimal? rightBreastVolume, string? notes = null)
    {
        try
        {
            var session = await GetSessionByIdAsync(sessionId);
            if (session == null)
                throw new ArgumentException("Session not found", nameof(sessionId));

            // End any active segments
            var activeSegments = session.Segments.Where(s => !s.EndTime.HasValue).ToList();
            foreach (var segment in activeSegments)
            {
                segment.EndTime = DateTime.UtcNow;
                segment.DurationMinutes = (int)(segment.EndTime.Value - segment.StartTime).TotalMinutes;
            }

            session.EndTime = DateTime.UtcNow;
            session.Status = PumpSessionStatus.Completed;
            session.LeftBreastVolume = leftBreastVolume;
            session.RightBreastVolume = rightBreastVolume;
            session.Notes = notes;
            session.UpdatedAt = DateTime.UtcNow;

            // Calculate total duration
            session.TotalDurationMinutes = session.Segments.Sum(s => s.DurationMinutes ?? 0);

            await _context.SaveChangesAsync();

            _logger.LogInformation("Completed session {SessionId}, total duration: {Duration} minutes", sessionId, session.TotalDurationMinutes);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error completing session {SessionId}", sessionId);
            throw;
        }
    }

    public async Task<List<PumpSession>> GetRecentSessionsAsync(int count = 10)
    {
        try
        {
            return await _context.PumpSessions
                .Include(s => s.Segments)
                .Where(s => s.Status == PumpSessionStatus.Completed)
                .OrderByDescending(s => s.StartTime)
                .Take(count)
                .ToListAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting recent pump sessions");
            throw;
        }
    }
}