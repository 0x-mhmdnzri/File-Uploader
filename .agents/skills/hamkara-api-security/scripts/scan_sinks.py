#!/usr/bin/env python3
"""
scan_sinks.py — triage scanner that greps YOUR source tree for dangerous-API "signatures"
(WAHH Ch.19 methodology). It produces LEADS to trace from source to sink, not verdicts.
Expect false positives/negatives; pair with a real SAST tool and manual review.

Usage:
  python scan_sinks.py <path> [--format md|json] [--min-severity low|med|high] [--max-hits 500]
Stdlib only (Python 3.8+).
"""
import argparse, json, os, re, sys

SEV = {"low": 0, "med": 1, "high": 2}
EXCL_DIRS = {".git", "node_modules", "vendor", "venv", ".venv", "__pycache__", "dist", "build", "target", ".next", ".tox", "site-packages", "bower_components", "bin", "obj", ".idea", ".vs"}
EXT_LANG = {
    ".py": "py", ".js": "js", ".jsx": "js", ".ts": "js", ".tsx": "js", ".mjs": "js", ".cjs": "js", ".vue": "js",
    ".java": "java", ".kt": "java", ".scala": "java", ".jsp": "java", ".php": "php", ".phtml": "php",
    ".rb": "rb", ".erb": "rb", ".go": "go", ".cs": "cs", ".cshtml": "cs", ".aspx": "cs", ".ascx": "cs",
    ".html": "html", ".htm": "html", ".sql": "sql", ".yml": "cfg", ".yaml": "cfg", ".json": "cfg",
    ".properties": "cfg", ".conf": "cfg", ".ini": "cfg", ".env": "cfg", ".xml": "cfg", ".config": "cfg",
    ".dockerfile": "docker", ".tf": "cfg", ".sh": "sh",
}
ALL = {"py", "js", "java", "php", "rb", "go", "cs", "html", "sql", "cfg", "docker", "sh"}

# (id, class, severity, langs, regex, hint)
RULES = [
 ("SQLI-1","SQL injection","high",{"py"},r"""(execute|executemany|raw|RawSQL|text)\s*\(\s*(f["']|["'][^"']*["']\s*(%|\.format|\+))""","Bind parameters; allow-list identifiers (06 §2)"),
 ("SQLI-2","SQL injection","high",{"js"},r"""(query|execute|\$queryRawUnsafe|\$executeRawUnsafe|raw|literal)\s*\(\s*`[^`]*\$\{""","Use parameterized queries/ORM binding (06 §2)"),
 ("SQLI-3","SQL injection","high",{"js"},r"""(query|execute)\s*\(\s*["'][^"']*["']\s*\+""","Concatenated SQL; use placeholders"),
 ("SQLI-4","SQL injection","high",{"java"},r"""(createQuery|createNativeQuery|executeQuery|executeUpdate|prepareStatement|createStatement)\s*\([^)]*\+""","Use named/positional parameters"),
 ("SQLI-5","SQL injection","high",{"php"},r"""(mysqli?_query|->query|->exec|pg_query)\s*\([^)]*(\$_(GET|POST|REQUEST|COOKIE)|\.\s*\$|"[^"]*\$\w+)""","Use PDO prepared statements"),
 ("SQLI-6","SQL injection","high",{"rb"},r"""(where|find_by_sql|execute|order|group|pluck)\s*\(\s*["'][^"']*#\{""","Use placeholders / hash conditions"),
 ("SQLI-7","SQL injection","high",{"go"},r"""(Query|Exec|QueryRow)(Context)?\s*\([^)]*(fmt\.Sprintf|\+)""","Use $1/? placeholders"),
 ("SQLI-8","SQL injection","high",{"cs"},r"""(FromSqlRaw|ExecuteSqlRaw|SqlCommand|CommandText)[^;\n]*(\+|\$")""","Use FromSqlInterpolated/parameters"),
 ("SQLI-9","SQL injection","med",{"sql"},r"""(EXEC\s*\(@|sp_executesql|EXECUTE\s+IMMEDIATE|PREPARE\s+\w+\s+FROM\s+CONCAT)""","Dynamic SQL inside DB code; parameterize"),
 ("NOSQL-1","NoSQL injection","high",{"js"},r"""(\$where|mapReduce|\.find(One)?\s*\(\s*req\.(body|query))""","Validate types, strip $-operators, avoid $where"),
 ("CMD-1","OS command injection","high",{"py"},r"""(os\.system|os\.popen|subprocess\.\w+\([^)]*shell\s*=\s*True|commands\.getoutput)""","Argument arrays, shell=False (06 §5)"),
 ("CMD-2","OS command injection","high",{"js"},r"""child_process|\b(exec|execSync)\s*\(\s*(`|["'][^"']*["']\s*\+|\w+\s*\))""","Use execFile/spawn without shell"),
 ("CMD-3","OS command injection","high",{"java"},r"""Runtime\.getRuntime\(\)\.exec|new\s+ProcessBuilder\s*\(\s*["']?(sh|bash|cmd)""","Avoid shell; arg arrays"),
 ("CMD-4","OS command injection","high",{"php"},r"""\b(exec|shell_exec|system|passthru|popen|proc_open)\s*\(|`[^`]*\$""","Avoid; escapeshellarg + allow-list at minimum"),
 ("CMD-5","OS command injection","high",{"rb"},r"""(system|exec|%x|IO\.popen|Open3\.\w+)\s*[\(\[{]?[^)\n]*#\{|`[^`]*#\{""","Use array form without shell"),
 ("CMD-6","OS command injection","high",{"go"},r"""exec\.Command\(\s*["'](sh|bash|cmd)["']""","Avoid shell; pass args separately"),
 ("CMD-7","OS command injection","high",{"cs"},r"""Process\.Start|ProcessStartInfo""","Review args; avoid shell execute"),
 ("EVAL-1","Code/expression eval","high",{"py"},r"""\b(eval|exec|compile)\s*\(|render_template_string\s*\(|Template\s*\(\s*(request|user|input)""","Never eval user data; fixed templates"),
 ("EVAL-2","Code/expression eval","high",{"js"},r"""\beval\s*\(|new\s+Function\s*\(|setTimeout\s*\(\s*["'`]|setInterval\s*\(\s*["'`]|vm\.run\w*""","Remove eval-like constructs"),
 ("EVAL-3","Code/expression eval","high",{"php"},r"""\b(eval|assert|create_function)\s*\(|preg_replace\s*\(\s*["'][^"']*/e["']""","Remove; never eval input"),
 ("EVAL-4","Code/expression eval","high",{"java"},r"""(ScriptEngine|parseExpression|OgnlUtil|MVEL\.eval|GroovyShell)""","Do not evaluate user-provided expressions"),
 ("EVAL-5","Code/expression eval","high",{"rb"},r"""\b(eval|instance_eval|class_eval|constantize|safe_constantize)\b|\.send\s*\(\s*params""","Allow-list methods/classes"),
 ("PATH-1","Path traversal / file access","high",{"py"},r"""(open|send_file|send_from_directory|FileResponse)\s*\([^)]*(request\.|params|args|form|input)""","Resolve & check base prefix; map IDs to files (06 §6)"),
 ("PATH-2","Path traversal / file access","high",{"js"},r"""(readFile(Sync)?|createReadStream|sendFile|unlink|writeFile(Sync)?|path\.join)\s*\([^)]*req\.(params|query|body)""","Resolve & verify within base dir"),
 ("PATH-3","Path traversal / file access","high",{"php"},r"""(include|require)(_once)?\s*\(?[^;\n]*\$_(GET|POST|REQUEST|COOKIE)|(fopen|file_get_contents|readfile|unlink|file_put_contents|move_uploaded_file)\s*\([^)]*\$_""","Never build paths from input; fixed map"),
 ("PATH-4","Path traversal / file access","med",{"java"},r"""new\s+File\s*\([^)]*(getParameter|@RequestParam|request\.)""","Canonicalize & verify prefix"),
 ("PATH-5","Path traversal / file access","med",{"go"},r"""(filepath|path)\.Join\([^)]*(r\.URL|FormValue|Query\(\)|Param)|http\.ServeFile\([^)]*r\.URL""","Clean + verify prefix"),
 ("XSS-1","XSS","high",{"js","html"},r"""\.(innerHTML|outerHTML)\s*=|insertAdjacentHTML\s*\(|document\.write(ln)?\s*\(|dangerouslySetInnerHTML|v-html|\[innerHTML\]""","Use textContent/escaping; sanitize with DOMPurify (07 §1)"),
 ("XSS-2","XSS","med",{"js"},r"""\$\([^)]*(location|hash|search|param)|\.html\s*\([^)]*(location|param|input)""","Avoid HTML sinks with untrusted data"),
 ("XSS-3","XSS","high",{"py","html"},r"""\|\s*safe\b|mark_safe\s*\(|autoescape\s+off|Markup\s*\(""","Remove unsafe markers on user data"),
 ("XSS-4","XSS","high",{"php"},r"""echo\s+[^;]*\$_(GET|POST|REQUEST|COOKIE|SERVER)|<\?=\s*\$_""","htmlspecialchars(..., ENT_QUOTES,'UTF-8')"),
 ("XSS-5","XSS","high",{"cs","html"},r"""Html\.Raw\s*\(|Response\.Write\s*\(|<%=\s*Request|ValidateRequest\s*=\s*"false"|\[AllowHtml\]|\[ValidateInput\(false\)\]""","Encode output; keep request validation on"),
 ("XSS-6","XSS","high",{"rb"},r"""\braw\s*\(|\.html_safe|render\s+inline:""","Avoid on user data"),
 ("XSS-7","XSS","high",{"java","html"},r"""<%=\s*request\.getParameter|\$\{param\.|th:utext|escapeXml\s*=\s*"false\"""","Escape output (c:out/fn:escapeXml)"),
 ("SSRF-1","SSRF / outbound request","med",{"py"},r"""requests\.(get|post|put|head|request)\s*\([^)]*(request\.|args|params|form|input|url)|urlopen\s*\(|verify\s*=\s*False""","Allow-list hosts, resolved-IP checks (06 §8); never verify=False"),
 ("SSRF-2","SSRF / outbound request","med",{"js"},r"""(axios|fetch|got|request|http\.get|https\.get|needle)\s*\(\s*(req\.|`|[a-zA-Z_]+\s*[,)])|rejectUnauthorized\s*:\s*false""","Validate destination; keep TLS verification"),
 ("SSRF-3","SSRF / outbound request","med",{"java"},r"""new\s+URL\s*\([^)]*(getParameter|@RequestParam)|HttpClient|RestTemplate\.(get|post)\w*\([^)]*\+""","Allow-list destinations"),
 ("SSRF-4","SSRF / outbound request","med",{"php"},r"""curl_setopt\([^)]*CURLOPT_URL[^)]*\$_|file_get_contents\s*\(\s*\$_|CURLOPT_SSL_VERIFYPEER\s*,\s*(0|false)""","Validate URL; keep SSL verify"),
 ("SSRF-5","SSRF / outbound request","high",{"go"},r"""InsecureSkipVerify\s*:\s*true|http\.(Get|Post)\s*\([^)]*(r\.|FormValue)""","Keep TLS verify; validate destination"),
 ("XXE-1","XXE","high",{"java"},r"""(DocumentBuilderFactory|SAXParserFactory|XMLInputFactory|TransformerFactory|SchemaFactory|XMLReaderFactory)\.new(Instance|Factory)""","Disable DOCTYPE/external entities (06 §7)"),
 ("XXE-2","XXE","med",{"py"},r"""(lxml|xml\.etree|xml\.dom\.minidom|xml\.sax)|resolve_entities\s*=\s*True""","Use defusedxml / disable entities"),
 ("XXE-3","XXE","high",{"php"},r"""LIBXML_NOENT|simplexml_load_(string|file)|DOMDocument|libxml_disable_entity_loader\s*\(\s*false""","Don't enable entity substitution"),
 ("XXE-4","XXE","med",{"cs"},r"""XmlDocument|XmlTextReader|DtdProcessing\s*=\s*DtdProcessing\.Parse|XmlResolver\s*=""","DtdProcessing.Prohibit; null resolver"),
 ("DESER-1","Insecure deserialization","high",{"py"},r"""pickle\.loads?|cPickle|marshal\.loads?|yaml\.load\s*\((?![^)]*SafeLoader)|shelve\.open|jsonpickle""","Use JSON + schema; yaml.safe_load"),
 ("DESER-2","Insecure deserialization","high",{"java"},r"""ObjectInputStream|readObject\s*\(|XMLDecoder|XStream|enableDefaultTyping|@JsonTypeInfo\s*\(\s*use\s*=\s*Id\.CLASS""","Avoid native deserialization; allow-list types"),
 ("DESER-3","Insecure deserialization","high",{"php"},r"""\bunserialize\s*\(""","Use json_decode"),
 ("DESER-4","Insecure deserialization","high",{"cs"},r"""BinaryFormatter|NetDataContractSerializer|LosFormatter|ObjectStateFormatter|TypeNameHandling\.(All|Auto|Objects|Arrays)""","Use System.Text.Json / safe settings"),
 ("DESER-5","Insecure deserialization","high",{"rb"},r"""Marshal\.load|YAML\.load\b(?!_file)""","Use JSON / YAML.safe_load"),
 ("DESER-6","Insecure deserialization","high",{"js"},r"""node-serialize|unserialize\s*\(|serialize-javascript.*eval""","Avoid; use JSON"),
 ("REDIR-1","Open redirect","med",{"py","js","java","php","rb","cs","go"},r"""(redirect|sendRedirect|HttpResponseRedirect|Location|redirect_to|Response\.Redirect|http\.Redirect)\s*[\(:]?[^;\n]*(request\.|req\.|params\[|getParameter|\$_(GET|POST|REQUEST)|r\.URL|FormValue|Query\()""","Allow-list/relative-only (07 §8)"),
 ("HDR-1","Header/CRLF injection","med",{"js","py","php","java"},r"""(setHeader|set_header|header|addHeader|add_header)\s*\([^)]*(req\.|request\.|\$_(GET|POST|REQUEST)|getParameter)""","Reject CR/LF; use framework APIs"),
 ("RAND-1","Weak randomness","med",{"js"},r"""Math\.random\s*\(""","Use crypto.randomBytes/randomUUID for secrets/tokens"),
 ("RAND-2","Weak randomness","med",{"py"},r"""\brandom\.(random|randint|choice|randrange|getrandbits)\s*\(""","Use secrets for tokens/keys"),
 ("RAND-3","Weak randomness","med",{"java"},r"""new\s+Random\s*\(|Math\.random\s*\(""","Use SecureRandom"),
 ("RAND-4","Weak randomness","med",{"php"},r"""\b(rand|mt_rand|uniqid|srand|mt_srand)\s*\(""","Use random_bytes/random_int"),
 ("RAND-5","Weak randomness","med",{"go"},r"""math/rand""","Use crypto/rand for secrets"),
 ("RAND-6","Weak randomness","med",{"cs"},r"""new\s+Random\s*\(""","Use RandomNumberGenerator"),
 ("CRYPTO-1","Weak crypto / password hashing","high",{"py","js","java","php","rb","go","cs"},r"""(md5|MD5|sha1|SHA1|SHA-1)\b[^\n]{0,60}(password|passwd|pwd)|(password|passwd|pwd)[^\n]{0,60}\b(md5|MD5|sha1|SHA1|SHA-1)\b""","Argon2id/bcrypt/scrypt (03 §2)"),
 ("CRYPTO-2","Weak crypto","high",{"py","js","java","php","rb","go","cs"},r"""\b(DES|3DES|RC4|ECB)\b|AES/ECB|MODE_ECB|Cipher\.getInstance\(\s*"AES"\s*\)|createCipher\s*\(""","Use AES-GCM/ChaCha20-Poly1305 with random nonce"),
 ("CRYPTO-3","Hard-coded secret","high",{"py","js","java","php","rb","go","cs","cfg","sh","docker"},r"""(?i)(secret|passwd|password|api[_-]?key|token|private[_-]?key)\s*[:=]\s*["'][A-Za-z0-9/+_\-]{12,}["']|AKIA[0-9A-Z]{16}|-----BEGIN (RSA |EC |OPENSSH )?PRIVATE KEY-----""","Move to secret manager; rotate if real"),
 ("TLS-1","TLS verification disabled","high",{"py","js","java","php","go","cs","sh"},r"""verify\s*=\s*False|rejectUnauthorized\s*:\s*false|InsecureSkipVerify\s*:\s*true|CURLOPT_SSL_VERIFY(PEER|HOST)\s*,\s*(0|false)|NODE_TLS_REJECT_UNAUTHORIZED\s*=\s*['"]?0|curl\s+[^|\n]*(-k|--insecure)|TrustAll|ServerCertificateCustomValidationCallback\s*=\s*[^;]*true""","Never disable certificate validation"),
 ("CSRF-1","CSRF disabled","high",{"py","java","rb","js","cs","php"},r"""@csrf_exempt|csrf\(\)\.disable|csrf\.disable|csrf\s*:\s*false|skip_before_action\s*:verify_authenticity_token|protect_from_forgery\s+with:\s*:null_session|IgnoreAntiforgeryToken|VerifyCsrfToken.*except""","Keep CSRF protection (07 §3)"),
 ("CORS-1","Permissive CORS","high",{"py","js","java","php","rb","go","cs","cfg"},r"""(?i)(allow[_-]?origin|origin)\s*[:=,(]\s*["']?\*|CORS_ORIGIN_ALLOW_ALL\s*=\s*True|allowedOrigins\(\s*"\*"|AllowAnyOrigin|Access-Control-Allow-Origin\s*:\s*\*|reflect.*origin""","Exact allow-list; no * with credentials (07 §6)"),
 ("MASS-1","Mass assignment","med",{"py","js","rb","java","php"},r"""Object\.assign\s*\([^)]*req\.body|(update|create|new)\s*\(\s*req\.body\s*\)|\*\*request\.(json|POST|data)|params\.permit!|\$guarded\s*=\s*\[\s*\]|fill\s*\(\s*\$request->all\(\)|@RequestBody\s+\w*(Entity|Model)\b""","DTO allow-list (02 §8)"),
 ("DEBUG-1","Debug/verbose config","high",{"py","js","java","php","cfg","cs","rb"},r"""(?i)\bDEBUG\s*=\s*True|app\.run\([^)]*debug\s*=\s*True|APP_DEBUG\s*=\s*true|display_errors\s*=\s*(On|1)|customErrors\s+mode\s*=\s*"Off"|<compilation[^>]*debug\s*=\s*"true"|include-stacktrace\s*[:=]\s*always|management\.endpoints\.web\.exposure\.include\s*[:=]\s*\*|NODE_ENV\s*[:=]\s*["']?development""","Disable in production (09 §1)"),
 ("COOKIE-1","Insecure cookie flags","med",{"py","js","java","php","cs","rb","cfg"},r"""(?i)(secure|httponly)\s*[:=]\s*(false|False|0)|SESSION_COOKIE_(SECURE|HTTPONLY)\s*=\s*False|samesite\s*[:=]\s*["']?none""","Secure; HttpOnly; SameSite (04 §2)"),
 ("SESS-1","Token in URL","med",{"js","py","java","php","cs"},r"""(?i)(jsessionid|sessionid|phpsessid|session_id|access_token|token)=\s*["'`]?\s*[+$\{]|\?(token|sid|session)=""","No tokens in URLs (04 §4)"),
 ("AUTHZ-1","Authorization from client data","med",{"py","js","java","php","rb","cs"},r"""(?i)(isAdmin|is_admin|role|userId|user_id|tenant_?id)\s*(=|:|\()\s*(req\.(body|query|params)|request\.(args|form|json|GET|POST)|\$_(GET|POST|REQUEST|COOKIE)|getParameter)""","Derive identity/role from session (05 §1)"),
 ("DOCK-1","Container runs as root / latest tag","med",{"docker"},r"""(?i)^\s*FROM\s+\S+:latest|^\s*USER\s+root|--privileged|ADD\s+https?://|chmod\s+(-R\s+)?777""","Pin digest, non-root, no privileged (14 §4)"),
 ("CFG-1","Wildcard exposure / permissive infra","med",{"cfg","sh"},r"""0\.0\.0\.0/0|"Action"\s*:\s*"\*"|"Resource"\s*:\s*"\*"|privileged\s*:\s*true|allowPrivilegeEscalation\s*:\s*true|hostNetwork\s*:\s*true|runAsUser\s*:\s*0\b""","Least privilege (10, 14)"),
 ("REGEX-1","Possible ReDoS","low",{"py","js","java","php","go","cs","rb"},r"""\((?:[^()\\]|\\.)*[+*](?:[^()\\]|\\.)*\)[+*]""","Avoid nested quantifiers on user input (06 §10)"),
 ("LOG-1","Sensitive data in logs","med",{"py","js","java","php","rb","go","cs"},r"""(?i)(log|logger|console|print|println|printf|puts)\w*\.?\w*\s*\([^)\n]*(password|passwd|secret|token|authorization|cookie|credit_?card|cvv|ssn)""","Redact secrets (09 §3)"),
 ("TODO-1","Security-flavored TODO/hidden feature","low",ALL,r"""(?i)(TODO|FIXME|HACK|XXX)[^\n]*(auth|security|password|admin|bypass|sanitize|validate|csrf|xss|inject|backdoor)|backdoor|debug\s*=\s*1|\?debug=""","Resolve before release (11 §7)"),
]
COMPILED = [(i, c, s, l, re.compile(rx), h) for i, c, s, l, rx, h in RULES]

def lang_of(path):
    base = os.path.basename(path).lower()
    if base == "dockerfile" or base.startswith("dockerfile."): return "docker"
    if base.startswith(".env"): return "cfg"
    return EXT_LANG.get(os.path.splitext(base)[1])

def scan(root, min_sev, max_hits):
    hits = []
    files = [root] if os.path.isfile(root) else None
    walker = [(os.path.dirname(root), [], [os.path.basename(root)])] if files else os.walk(root)
    for dp, dns, fns in walker:
        dns[:] = [d for d in dns if d not in EXCL_DIRS and not d.endswith(".egg-info")]
        for fn in fns:
            p = os.path.join(dp, fn)
            lang = lang_of(p)
            if not lang: continue
            try:
                if os.path.getsize(p) > 1_500_000: continue
                with open(p, "r", encoding="utf-8", errors="ignore") as fh:
                    lines = fh.readlines()
            except OSError:
                continue
            if fn.endswith((".min.js", ".map")): continue
            for n, line in enumerate(lines, 1):
                if len(line) > 600: line = line[:600]
                for rid, cls, sev, langs, rx, hint in COMPILED:
                    if lang in langs and SEV[sev] >= SEV[min_sev] and rx.search(line):
                        hits.append({"rule": rid, "class": cls, "severity": sev, "file": os.path.relpath(p, root if os.path.isdir(root) else os.path.dirname(root)),
                                     "line": n, "hint": hint})
                        if len(hits) >= max_hits: return hits
    return hits

def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("path")
    ap.add_argument("--format", choices=["md", "json"], default="md")
    ap.add_argument("--min-severity", choices=list(SEV), default="low")
    ap.add_argument("--max-hits", type=int, default=500)
    a = ap.parse_args()
    if not os.path.exists(a.path):
        sys.exit(f"path not found: {a.path}")
    hits = scan(a.path, a.min_severity, a.max_hits)
    hits.sort(key=lambda h: (-SEV[h["severity"]], h["class"], h["file"], h["line"]))
    if a.format == "json":
        print(json.dumps(hits, indent=2)); return
    print(f"# Sink scan: {len(hits)} lead(s)\n")
    cur = None
    for h in hits:
        key = (h["severity"], h["class"])
        if key != cur:
            print(f"\n## [{h['severity'].upper()}] {h['class']}"); cur = key
        print(f"- `{h['file']}:{h['line']}` ({h['rule']})\n  - fix: {h['hint']}")
    print("\n> Leads only. Trace source→sink, confirm exploitability, and fix at the root. See references/11-secure-code-review.md.")

if __name__ == "__main__":
    main()
