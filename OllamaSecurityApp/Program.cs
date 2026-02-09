using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Http.Timeouts;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;
using OllamaSharp;
using OllamaSharp.Models;
using System.Text;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Collections.Concurrent;
using System.Threading.RateLimiting;

var builder = WebApplication.CreateBuilder(args);

// =====================
// CONFIG
// =====================
var ollamaUrl = builder.Configuration["Ollama:BaseUrl"]
	?? "http://localhost:11434";

var jwtKey = builder.Configuration["Jwt:Key"]
	?? "KunciRahasiaGarraMin32Karakter!!123";

builder.Configuration["Jwt:Issuer"] ??= "OllamaAPI";
builder.Configuration["Jwt:Audience"] ??= "OllamaClient";

// =====================
// SERVICES
// =====================

// Ollama
builder.Services.AddSingleton<IOllamaApiClient>(
	new OllamaApiClient(ollamaUrl)
);

// JWT
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
	.AddJwtBearer(options =>
	{
		options.TokenValidationParameters = new TokenValidationParameters
		{
			ValidateIssuer = true,
			ValidateAudience = true,
			ValidateLifetime = true,
			ValidIssuer = builder.Configuration["Jwt:Issuer"],
			ValidAudience = builder.Configuration["Jwt:Audience"],
			IssuerSigningKey = new SymmetricSecurityKey(
				Encoding.UTF8.GetBytes(jwtKey))
		};
	});

builder.Services.AddAuthorization();

// Rate Limit
builder.Services.AddRateLimiter(options =>
{
	options.AddFixedWindowLimiter("ChatPolicy", opt =>
	{
		opt.PermitLimit = 5;
		opt.Window = TimeSpan.FromSeconds(30);
		opt.QueueProcessingOrder = QueueProcessingOrder.OldestFirst;
		opt.QueueLimit = 2;
	});
});

// Timeout
builder.Services.AddRequestTimeouts(options =>
{
	options.AddPolicy("OllamaTimeout", TimeSpan.FromSeconds(60));
});

// Swagger
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
	c.SwaggerDoc("v1", new OpenApiInfo
	{
		Title = "Ollama Security API",
		Version = "v1"
	});

	c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
	{
		Name = "Authorization",
		Type = SecuritySchemeType.Http,
		Scheme = "Bearer",
		BearerFormat = "JWT",
		In = ParameterLocation.Header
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
			Array.Empty<string>()
		}
	});
});

var app = builder.Build();

// =====================
// MIDDLEWARE (URUTAN PENTING)
// =====================
if (app.Environment.IsDevelopment())
{
	app.UseSwagger();
	app.UseSwaggerUI();
}

app.UseHttpsRedirection();

// 👉 FRONTEND
app.UseDefaultFiles();   // load index.html
app.UseStaticFiles();    // wwwroot

app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
app.UseRequestTimeouts();

// =====================
// ENDPOINTS
// =====================

// ---- LOGIN ----
app.MapPost("/api/login", [AllowAnonymous] (
	UserLoginRequest model,
	IConfiguration config
) =>
{
	if (model.Username == "garra" && model.Password == "password123")
	{
		var claims = new[]
		{
			new Claim(JwtRegisteredClaimNames.Sub, model.Username),
			new Claim(ClaimTypes.Name, model.Username)
		};

		var key = new SymmetricSecurityKey(
			Encoding.UTF8.GetBytes(config["Jwt:Key"]!)
		);

		var creds = new SigningCredentials(
			key, SecurityAlgorithms.HmacSha256);

		var token = new JwtSecurityToken(
			issuer: config["Jwt:Issuer"],
			audience: config["Jwt:Audience"],
			claims: claims,
			expires: DateTime.Now.AddHours(2),
			signingCredentials: creds
		);

		return Results.Ok(new
		{
			token = new JwtSecurityTokenHandler().WriteToken(token)
		});
	}

	return Results.Unauthorized();
});

// ---- PULL MODEL ----
app.MapPost("/api/pull", async (
	string modelName,
	IOllamaApiClient ollama
) =>
{
	await foreach (var status in ollama.PullModelAsync(modelName))
	{
		Console.WriteLine($"Progress: {status.Percent}%");
	}

	return Results.Ok($"Model {modelName} ready.");
});

// ---- CHAT ----
app.MapPost("/api/chat", [Authorize] async (
	ChatRequest request,
	IOllamaApiClient ollama,
	HttpContext http
) =>
{
	var userId =
		http.User.FindFirstValue(ClaimTypes.Name)
		?? "anonymous";

	var history = ChatMemoryStore.Memory.GetOrAdd(
		userId, _ => new List<string>());

	var memoryText = string.Join("\n", history);

	var prompt = $"""
Percakapan sebelumnya:
{memoryText}

User: {request.Prompt}
Assistant:
""";

	var fullResponse = new StringBuilder();

	await foreach (var chunk in ollama.GenerateAsync(
	new GenerateRequest
	{
		Model = "llama3.2:1b",
		Prompt = prompt,
		Options = new RequestOptions
		{
			Temperature = 0.7f,
			NumPredict = 128
		}
	}))
	{
		if (!string.IsNullOrWhiteSpace(chunk?.Response))
			fullResponse.Append(chunk.Response);
	}


	var answer = fullResponse.ToString();

	history.Add($"User: {request.Prompt}");
	history.Add($"Assistant: {answer}");

	if (history.Count > 10)
		history.RemoveRange(0, history.Count - 10);

	return Results.Ok(new
	{
		user = userId,
		answer
	});
})
.RequireRateLimiting("ChatPolicy")
.WithRequestTimeout("OllamaTimeout");

app.Run();

// =====================
// MEMORY STORE
// =====================
static class ChatMemoryStore
{
	public static ConcurrentDictionary<string, List<string>> Memory = new();
}

// =====================
// MODELS
// =====================
public record UserLoginRequest(string Username, string Password);
public record ChatRequest(string Prompt);
