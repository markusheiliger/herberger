"""Seed the performance stamp through its public APIs and captured invitation mail."""

import http.cookiejar
import json
import re
import secrets
import ssl
import time
from urllib.error import HTTPError
from urllib.parse import quote
from urllib.request import HTTPCookieProcessor, HTTPSHandler, Request, build_opener

MANAGEMENT = "/api/management/v1"
CLIENT = "/api/client/v1"
STAFF = "/api/staff/v1"


def wait_for(description, probe, timeout=90, interval=0.5):
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        if value := probe():
            return value
        time.sleep(interval)
    raise TimeoutError(f"Timed out waiting for {description}")


class Api:
    def __init__(self, base, certificate=None, *, cookies=False, token=None):
        self.base = base
        self.token = token
        self.cookies = http.cookiejar.CookieJar()
        context = ssl.create_default_context(cafile=certificate)
        handlers = [HTTPSHandler(context=context)]
        if cookies:
            handlers.append(HTTPCookieProcessor(self.cookies))
        self.opener = build_opener(*handlers)

    def request(self, path, *, method="GET", body=None, status=200, headers=None):
        headers = dict(headers or {})
        if self.token:
            headers["Authorization"] = f"Bearer {self.token}"
        if method not in ("GET", "HEAD"):
            for cookie in self.cookies:
                if cookie.name == "XSRF-TOKEN":
                    headers["X-XSRF-TOKEN"] = cookie.value
        if body is not None:
            if isinstance(body, bytes):
                headers["Content-Type"] = "application/octet-stream"
            else:
                headers["Content-Type"] = "application/json"
                body = json.dumps(body).encode()
        request = Request(self.base + path, data=body, headers=headers, method=method)
        try:
            with self.opener.open(request, timeout=15) as response:
                if response.status != status:
                    raise RuntimeError(f"{method} {label(path)}: expected {status}, got {response.status}")
                data = response.read()
                return json.loads(data) if data else None
        except HTTPError as error:
            raise RuntimeError(f"{method} {label(path)}: expected {status}, got HTTP {error.code}") from None


def label(path):
    # Invitation activation URLs contain credentials.
    if path.startswith(MANAGEMENT + "/auth/invitations/"):
        return MANAGEMENT + "/auth/invitations/<token>/activate"
    return path


def activate(api, mail, email):
    def invitation():
        for message in mail.request("/api/v1/messages")["messages"] or []:
            if any(address["Address"] == email for address in message["To"]):
                detail = mail.request("/api/v1/message/" + message["ID"])
                if match := re.search(r"/invitations/([^\s\"<>]+)", detail["Text"]):
                    return match[1]
        return None

    token = wait_for(f"invitation for {email}", invitation)
    password = "Aa1!" + secrets.token_urlsafe(24)
    api.request(MANAGEMENT + f"/auth/invitations/{quote(token, safe='')}/activate",
                method="POST", body={"password": password}, status=204)
    return {"email": email, "password": password}


def seed(base, mail_url, certificate, admin_email, *, managers=0):
    mail = Api(mail_url)
    anonymous = Api(base, certificate)
    admin_login = activate(anonymous, mail, admin_email)
    admin = Api(base, certificate, cookies=True)
    admin.request(MANAGEMENT + "/auth/sign-in", method="POST", body=admin_login)
    admin.request(MANAGEMENT + "/me")

    coach_email = "coach@example.org"
    coach = admin.request(MANAGEMENT + "/members/invitations", method="POST", status=201,
                          body={"email": coach_email, "displayName": "Test Coach", "isAdministrator": False})
    coach_login = activate(anonymous, mail, coach_email)
    team = admin.request(MANAGEMENT + "/teams", method="POST", body={"name": "Performance Team"}, status=201)
    admin.request(MANAGEMENT + f"/teams/{team['id']}/coaches", method="PUT",
                  body={"memberIds": [coach["id"]]}, headers={"If-Match": f'"{team["version"]}"'})
    token = anonymous.request(CLIENT + "/auth/token", method="POST", body=coach_login)["accessToken"]
    client = Api(base, certificate, token=token)
    match = client.request(CLIENT + f"/teams/{team['id']}/matches", method="POST",
                           body={"title": "Performance Match"}, status=201)
    staff = []
    for number in range(managers):
        manager = admin.request(MANAGEMENT + "/staff-managers", method="POST", status=201, body={
            "displayName": f"Performance Manager {number}", "contactEmail": f"manager{number}@example.org",
        })
        staff.append((manager["id"], Api(base, certificate, token=manager["secret"])))
    return admin_login, coach_login, client, match["id"], staff


def stage_upload(client, match_id, file):
    root = CLIENT + f"/matches/{match_id}/videos/uploads"
    mime_type = "video/mp4" if file.suffix == ".mp4" else "video/x-matroska"
    upload = client.request(root, method="POST", status=201,
                            body={"fileName": file.name, "sizeBytes": file.stat().st_size, "contentType": mime_type})
    path = root + "/" + upload["uploadId"]
    with file.open("rb") as stream:
        for number in range(1, upload["partCount"] + 1):
            part = stream.read(upload["partSizeBytes"])
            client.request(f"{path}/parts/{number}", method="PUT", body=part, status=204)
    return path


def complete_upload(client, path):
    return client.request(path + "/complete", method="POST", status=202)["videoId"]


def ready_video(client, video_id):
    def accepted():
        video = client.request(CLIENT + f"/videos/{video_id}")
        if video["inspectionState"] == "rejected":
            raise RuntimeError(f"Generated test video was rejected: {video['rejectionReason']}")
        return video["inspectionState"] == "accepted"

    wait_for(f"video {video_id} to be accepted", accepted, timeout=180)
