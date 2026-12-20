Super Kayyem (سوبر قيم)

Super Kayyem is an interactive Arabic children's digital library and educational platform built with React + Vite on the frontend and ASP.NET Core (.NET 10) + MongoDB Atlas + Cloudinary on the backend. It features a 3D RTL Flipbook story reader, a comprehensive Admin Dashboard with live analytics and PDF reporting, Parent Awareness Articles, and a Freemium/Subscription access model.

Tech Stack

Frontend (client/): React, Vite, React Router, PDF.js (pdfjs-dist), RTL Arabic UI.

Backend (server/): ASP.NET Core MVC & Web API, MongoDB.EntityFrameworkCore, CloudinaryDotNet, Razor Views (Admin Panel), Cookie Authentication.

Database & Media: MongoDB Atlas & Cloudinary.

Testing (tests/): xUnit (SuperKayyem.Tests).

Prerequisites

Before running the project, make sure you have the following installed:

Git

.NET 10 SDK (or the version specified in server/SuperKayyem.csproj)

Node.js (v20 LTS or newer)

Quick Start Guide

1. Clone the Repository

git clone https://github.com/Eldamarany1/super_kayyem_website.git
cd super_kayyem_website


(If you are working on a specific branch, e.g. development or Security_Vulnerable, clone it directly using git clone -b <branch_name> ...)

2. Configure Environment Settings (server/appsettings.json)

For security reasons, server/appsettings.json is excluded via .gitignore.

Duplicate server/appsettings.Example.json and rename it to server/appsettings.json (or obtain it from the project owner).

Fill in your MongoDB Atlas and Cloudinary credentials:

{
  "Logging": {
    "LogLevel": {
      "Default": "Information",
      "Microsoft.AspNetCore": "Warning"
    }
  },
  "MongoDBSettings": {
    "AtlasURI": "mongodb+srv://<username>:<password>@<cluster-url>/?retryWrites=true&w=majority",
    "DatabaseName": "SuperKayyemDb"
  },
  "Cloudinary": {
    "CloudName": "<YOUR_CLOUD_NAME>",
    "ApiKey": "<YOUR_API_KEY>",
    "ApiSecret": "<YOUR_API_SECRET>"
  },
  "AllowedHosts": "*"
}


MongoDB Atlas Note: Ensure your IP (or 0.0.0.0/0 for dynamic IPs during development) is whitelisted under Network Access in MongoDB Atlas.

Cloudinary Note: Enable Allow delivery of PDF and ZIP files under Settings -> Security in your Cloudinary console.

3. Install Dependencies & Run the Backend (server/)

# Restore NuGet packages
dotnet restore SuperKayyem.sln

# (Optional) Trust local HTTPS dev certificate
dotnet dev-certs https --trust

# Run the backend server
cd server
dotnet run


The Admin Panel & Backend API will be available at http://localhost:5080 (or the port shown in your terminal).

Default Seeded SuperAdmin Login: Check server/Data/AdminUserSeedData.cs for the initial SuperAdmin credentials.

4. Install Dependencies & Run the Frontend (client/)

Open a second terminal window:

cd client
npm install
npm run dev


The React application will be available at http://localhost:5173.

Running on Local Network (Wi-Fi / Mobile Testing)

To allow other devices or teammates on the same Wi-Fi/Hotspot to access your local instance:

Find your local IPv4 Address using ipconfig (Windows) or ifconfig (macOS/Linux).

Run Backend:

cd server
dotnet run --urls "http://0.0.0.0:5080"


Run Frontend:

cd client
npm run dev -- --host


Open http://<YOUR_IPV4>:5173 (Frontend) or http://<YOUR_IPV4>:5080 (Admin Panel) from any device on the same network.

Running Unit Tests

dotnet test SuperKayyem.sln
