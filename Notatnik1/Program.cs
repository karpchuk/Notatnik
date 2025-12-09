using Data;
using DTOs;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;
using Models;
using Services;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;

var builder = WebApplication.CreateBuilder(args);

// EF Core
builder.Services.AddDbContext<AppDbContext>(opt =>
    opt.UseSqlite(builder.Configuration.GetConnectionString("DefaultConnection")));

// JWT
var jwtKey = builder.Configuration["Jwt:Key"] ?? "dev-secret-key-change-me";
var jwtIssuer = builder.Configuration["Jwt:Issuer"] ?? "NotesApi";
var jwtAudience = builder.Configuration["Jwt:Audience"] ?? "NotesApiClients";
var signingKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey));

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(opt =>
    {
        opt.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwtIssuer,
            ValidateAudience = true,
            ValidAudience = jwtAudience,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = signingKey,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.Zero
        };
    });

builder.Services.AddAuthorization();

// Swagger
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.ApiKey,
        Scheme = "Bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header,
        Description = "Wpisz: Bearer {twój JWT token}"
    });

    c.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference
                {
                    Type = ReferenceType.SecurityScheme,
                    Id = "Bearer"
                }
            },
            new string[] {}
        }
    });
});

// Services
builder.Services.AddSingleton(new JwtTokenService(jwtIssuer, jwtAudience, signingKey));
builder.Services.AddSingleton<PasswordHasher>();

var app = builder.Build();

// Auto-migrate on startup
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    db.Database.Migrate();
}

// Swagger middleware – tylko w Development
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

// Middleware
app.UseHttpsRedirection();
app.UseAuthentication();
app.UseAuthorization();

// Auth endpoints
app.MapPost("/register/", async (RegisterRequest req, AppDbContext db, PasswordHasher hasher) =>
{
    if (string.IsNullOrWhiteSpace(req.Email) || string.IsNullOrWhiteSpace(req.Password))
        return Results.BadRequest("Invalid email or password");

    var existing = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Email == req.Email);
    if (existing is not null)
        return Results.Conflict("Email already registered");

    var (hash, salt) = hasher.Hash(req.Password);

    var user = new User
    {
        Email = req.Email.Trim(),
        PasswordHash = hash,
        PasswordSalt = salt
    };

    db.Users.Add(user);
    await db.SaveChangesAsync();

    return Results.Created($"/register/", new { email = user.Email });
});

app.MapPost("/login/", async (LoginRequest req, AppDbContext db, PasswordHasher hasher, JwtTokenService jwt) =>
{
    if (string.IsNullOrWhiteSpace(req.Email) || string.IsNullOrWhiteSpace(req.Password))
        return Results.BadRequest("Invalid email or password");

    var user = await db.Users.FirstOrDefaultAsync(u => u.Email == req.Email);
    if (user is null) return Results.Unauthorized();

    var valid = hasher.Verify(req.Password, user.PasswordHash, user.PasswordSalt);
    if (!valid) return Results.Unauthorized();

    // Upewnij si?, ?e JwtTokenService dodaje zarówno sub (Id), jak i email
    var token = jwt.GenerateToken(user.Id.ToString(), user.Email);
    return Results.Text(token, "text/plain", Encoding.UTF8);
});

// Notes endpoints (authorized) – u?ywaj? helpera GetCurrentUserAsync
app.MapGet("/notes/", async (AppDbContext db, ClaimsPrincipal user) =>
{
    var currentUser = await GetCurrentUserAsync(db, user);
    if (currentUser is null) return Results.BadRequest("User does not exist");

    var notes = await db.Notes
        .Where(n => n.UserId == currentUser.Id)
        .Select(n => new NoteResponseDto { id = n.Id, content = n.Content })
        .ToListAsync();

    return Results.Ok(notes);
}).RequireAuthorization();

app.MapGet("/notes/{id:int}", async (int id, AppDbContext db, ClaimsPrincipal user) =>
{
    var currentUser = await GetCurrentUserAsync(db, user);
    if (currentUser is null) return Results.BadRequest("User does not exist");

    var note = await db.Notes
        .Where(n => n.Id == id && n.UserId == currentUser.Id)
        .Select(n => new NoteResponseDto { id = n.Id, content = n.Content })
        .FirstOrDefaultAsync();

    return note is null ? Results.NotFound() : Results.Ok(note);
}).RequireAuthorization();

app.MapPost("/notes/", async (NoteCreateUpdateDto req, AppDbContext db, ClaimsPrincipal user) =>
{
    var currentUser = await GetCurrentUserAsync(db, user);
    if (currentUser is null) return Results.BadRequest("User does not exist");

    if (req is null || string.IsNullOrWhiteSpace(req.content))
        return Results.BadRequest("Content is required");

    var note = new Note
    {
        Content = req.content.Trim(),
        UserId = currentUser.Id
    };

    db.Notes.Add(note);
    await db.SaveChangesAsync();

    var dto = new NoteResponseDto { id = note.Id, content = note.Content };
    return Results.Created($"/notes/{note.Id}", dto);
}).RequireAuthorization();

app.MapPut("/notes/{id:int}", async (int id, NoteCreateUpdateDto req, AppDbContext db, ClaimsPrincipal user) =>
{
    var currentUser = await GetCurrentUserAsync(db, user);
    if (currentUser is null) return Results.BadRequest("User does not exist");

    var note = await db.Notes.FirstOrDefaultAsync(n => n.Id == id && n.UserId == currentUser.Id);
    if (note is null) return Results.NotFound();

    if (req is null || string.IsNullOrWhiteSpace(req.content))
        return Results.BadRequest("Content is required");

    note.Content = req.content.Trim();
    await db.SaveChangesAsync();

    var dto = new NoteResponseDto { id = note.Id, content = note.Content };
    return Results.Ok(dto);
}).RequireAuthorization();

app.MapDelete("/notes/{id:int}", async (int id, AppDbContext db, ClaimsPrincipal user) =>
{
    var currentUser = await GetCurrentUserAsync(db, user);
    if (currentUser is null) return Results.BadRequest("User does not exist");

    var note = await db.Notes.FirstOrDefaultAsync(n => n.Id == id && n.UserId == currentUser.Id);
    if (note is null) return Results.NotFound();

    db.Notes.Remove(note);
    await db.SaveChangesAsync();
    return Results.NoContent();
}).RequireAuthorization();

app.Run();

// Helpers
static async Task<User?> GetCurrentUserAsync(AppDbContext db, ClaimsPrincipal user)
{
    // 1) Spróbuj po emailu z JWT (typ claimu "email")
    var email = user.FindFirstValue(JwtRegisteredClaimNames.Email)
                ?? user.FindFirstValue(ClaimTypes.Email); // niektóre biblioteki u?ywaj? ClaimTypes.Email
    if (!string.IsNullOrWhiteSpace(email))
    {
        var byEmail = await db.Users.FirstOrDefaultAsync(u => u.Email == email);
        if (byEmail is not null) return byEmail;
    }

    // 2) Fallback: po sub (Id) z JWT
    var sub = user.FindFirstValue(JwtRegisteredClaimNames.Sub);
    if (int.TryParse(sub, out var id))
    {
        var byId = await db.Users.FindAsync(id);
        if (byId is not null) return byId;
    }

    return null;
}
