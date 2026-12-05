#!/usr/bin/env python3
# -*- coding: utf-8 -*-
(
    '\nCIP HTML Presentation Renderer\n\nGenerates a professional HTML presentation from CIP mockup imag'
    'es\nwith detailed descriptions, concepts, and brand guidelines.\n'
)

import argparse
import json
import os
import sys
import base64
from pathlib import Path
from datetime import datetime

# Add parent directory for imports
sys.path.insert(0, str(Path(__file__).parent))
from core import search, get_cip_brief

# Deliverable descriptions for presentation
DELIVERABLE_INFO = {
    "business card": {
        "title": "Business Card",
        "concept": "First impression touchpoint for professional networking",
        "purpose": "Creates memorable brand recall during business exchanges",
        "specs": "Standard 3.5 x 2 inches, premium paper stock",
    },
    "letterhead": {
        "title": "Letterhead",
        "concept": "Official correspondence identity",
        "purpose": "Establishes credibility and professionalism in written communications",
        "specs": "A4/Letter size, digital and print versions",
    },
    "document template": {
        "title": "Document Template",
        "concept": "Branded document system for internal and external use",
        "purpose": "Ensures consistent brand representation across all documents",
        "specs": "Multiple formats: Word, PDF, Google Docs compatible",
    },
    "reception signage": {
        "title": "Reception Signage",
        "concept": "Brand presence in physical office environment",
        "purpose": "Creates strong first impression for visitors and reinforces brand identity",
        "specs": "3D dimensional letters, backlit LED options, premium materials",
    },
    "office signage": {
        "title": "Office Signage",
        "concept": "Wayfinding and brand presence system",
        "purpose": "Guides visitors while maintaining consistent brand experience",
        "specs": "Modular system with directional and informational signs",
    },
    "polo shirt": {
        "title": "Polo Shirt",
        "concept": "Professional team apparel",
        "purpose": "Creates unified team identity and brand ambassadorship",
        "specs": "Premium pique cotton, embroidered logo on left chest",
    },
    "t-shirt": {
        "title": "T-Shirt",
        "concept": "Casual brand apparel",
        "purpose": "Extends brand reach through everyday wear and promotional events",
        "specs": "High-quality cotton, screen print or embroidery options",
    },
    "vehicle": {
        "title": "Vehicle Branding",
        "concept": "Mobile brand advertising",
        "purpose": "Transforms fleet into moving billboards for maximum visibility",
        "specs": "Partial or full wrap, vinyl graphics, weather-resistant",
    },
    "van": {
        "title": "Van Branding",
        "concept": "Commercial vehicle identity",
        "purpose": "Professional fleet presence for service and delivery operations",
        "specs": "Full wrap design, high-visibility contact information",
    },
    "car": {
        "title": "Car Branding",
        "concept": "Executive vehicle identity",
        "purpose": "Professional presence for corporate and sales teams",
        "specs": "Subtle branding, door panels and rear window",
    },
    "envelope": {
        "title": "Envelope",
        "concept": "Branded mail correspondence",
        "purpose": "Extends brand identity to all outgoing mail",
        "specs": "DL, C4, C5 sizes with logo placement",
    },
    "folder": {
        "title": "Presentation Folder",
        "concept": "Document organization with brand identity",
        "purpose": "Professional presentation of proposals and materials",
        "specs": "A4/Letter pocket folder with die-cut design",
    },
}


def get_image_base64(image_path):
    """Convert image to base64 for embedding in HTML"""
    try:
        with open(image_path, "rb") as f:
            return base64.b64encode(f.read()).decode('utf-8')
    except Exception as e:
        print(f"Warning: Could not load image {image_path}: {e}")
        return None


def get_deliverable_info(filename):
    """Extract deliverable type from filename and get info"""
    filename_lower = filename.lower()
    for key, info in DELIVERABLE_INFO.items():
        if key.replace(" ", "-") in filename_lower or key.replace(" ", "_") in filename_lower:
            return info
    # Default info
    return {
        "title": filename.replace("-", " ").replace("_", " ").title(),
        "concept": "Brand identity application",
        "purpose": "Extends brand presence across touchpoints",
        "specs": "Custom specifications",
    }


def generate_html(brand_name, industry, images_dir, output_path=None, style=None):
    """Generate HTML presentation from CIP images"""

    images_dir = Path(images_dir)
    if not images_dir.exists():
        print(f"Error: Directory not found: {images_dir}")
        return None

    # Get all PNG images
    images = sorted(images_dir.glob("*.png"))
    if not images:
        print(f"Error: No PNG images found in {images_dir}")
        return None

    # Get CIP brief for brand info
    brief = get_cip_brief(brand_name, industry, style)
    style_info = brief.get("style", {})
    industry_info = brief.get("industry", {})

    # Build HTML
    html_parts = [
        (
            '<!DOCTYPE html>\n<html lang="en">\n<head>\n    <meta charset="UTF-8">\n    <meta name="viewport"'
            ' content="width=device-width, initial-scale=1.0">\n    <title>'
            f'{brand_name}'
            ' - Corporate Identity Program</title>\n    <style>\n        * {\n            margin: 0;\n       '
            '     padding: 0;\n            box-sizing: border-box;\n        }\n        body {\n            fo'
            "nt-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, Oxygen, Ubuntu, sans-serif"
            ';\n            background: #0a0a0a;\n            color: #ffffff;\n            line-height: 1.6;'
            '\n        }\n        .hero {\n            min-height: 100vh;\n            display: flex;\n       '
            '     flex-direction: column;\n            justify-content: center;\n            align-items: c'
            'enter;\n            text-align: center;\n            padding: 4rem 2rem;\n            backgroun'
            'd: linear-gradient(135deg, #1a1a2e 0%, #0a0a0a 100%);\n        }\n        .hero h1 {\n         '
            '   font-size: 4rem;\n            font-weight: 700;\n            letter-spacing: -0.02em;\n     '
            '       margin-bottom: 1rem;\n            background: linear-gradient(135deg, #ffffff 0%, #888'
            '888 100%);\n            -webkit-background-clip: text;\n            -webkit-text-fill-color: t'
            'ransparent;\n        }\n        .hero .subtitle {\n            font-size: 1.5rem;\n            c'
            'olor: #888;\n            margin-bottom: 3rem;\n        }\n        .hero .meta {\n            dis'
            'play: flex;\n            gap: 3rem;\n            flex-wrap: wrap;\n            justify-content:'
            ' center;\n        }\n        .hero .meta-item {\n            text-align: center;\n        }\n    '
            '    .hero .meta-label {\n            font-size: 0.75rem;\n            text-transform: uppercas'
            'e;\n            letter-spacing: 0.1em;\n            color: #666;\n            margin-bottom: 0.'
            '5rem;\n        }\n        .hero .meta-value {\n            font-size: 1rem;\n            color: '
            '#ccc;\n        }\n        .section {\n            padding: 6rem 2rem;\n            max-width: 14'
            '00px;\n            margin: 0 auto;\n        }\n        .section-title {\n            font-size: '
            '2.5rem;\n            font-weight: 600;\n            margin-bottom: 1rem;\n            color: #f'
            'ff;\n        }\n        .section-subtitle {\n            font-size: 1.1rem;\n            color: '
            '#888;\n            margin-bottom: 4rem;\n            max-width: 600px;\n        }\n        .deli'
            'verable {\n            display: grid;\n            grid-template-columns: 1fr 1fr;\n           '
            ' gap: 4rem;\n            margin-bottom: 8rem;\n            align-items: center;\n        }\n    '
            '    .deliverable:nth-child(even) {\n            direction: rtl;\n        }\n        .deliverabl'
            'e:nth-child(even) > * {\n            direction: ltr;\n        }\n        .deliverable-image {\n '
            '           position: relative;\n            border-radius: 16px;\n            overflow: hidden'
            ';\n            box-shadow: 0 25px 50px -12px rgba(0, 0, 0, 0.5);\n        }\n        .deliverab'
            'le-image img {\n            width: 100%;\n            height: auto;\n            display: block'
            ';\n        }\n        .deliverable-content {\n            padding: 2rem 0;\n        }\n        .d'
            'eliverable-title {\n            font-size: 2rem;\n            font-weight: 600;\n            ma'
            'rgin-bottom: 1rem;\n            color: #fff;\n        }\n        .deliverable-concept {\n       '
            '     font-size: 1.1rem;\n            color: #aaa;\n            margin-bottom: 1.5rem;\n        '
            '    font-style: italic;\n        }\n        .deliverable-purpose {\n            font-size: 1rem'
            ';\n            color: #888;\n            margin-bottom: 1.5rem;\n            line-height: 1.8;\n'
            '        }\n        .deliverable-specs {\n            display: inline-block;\n            paddin'
            'g: 0.5rem 1rem;\n            background: rgba(255, 255, 255, 0.05);\n            border-radius'
            ': 8px;\n            font-size: 0.85rem;\n            color: #666;\n        }\n        .color-pal'
            'ette {\n            display: flex;\n            gap: 1rem;\n            margin-top: 2rem;\n     '
            '   }\n        .color-swatch {\n            width: 60px;\n            height: 60px;\n            '
            'border-radius: 12px;\n            box-shadow: 0 4px 12px rgba(0, 0, 0, 0.3);\n        }\n      '
            '  .footer {\n            text-align: center;\n            padding: 4rem 2rem;\n            bord'
            'er-top: 1px solid #222;\n            color: #666;\n        }\n        .footer p {\n            m'
            'argin-bottom: 0.5rem;\n        }\n        @media (max-width: 900px) {\n            .hero h1 {\n '
            '               font-size: 2.5rem;\n            }\n            .deliverable {\n                g'
            'rid-template-columns: 1fr;\n                gap: 2rem;\n            }\n            .deliverable'
            ':nth-child(even) {\n                direction: ltr;\n            }\n        }\n    </style>\n</he'
            'ad>\n<body>\n    <section class="hero">\n        <h1>'
            f'{brand_name}'
            '</h1>\n        <p class="subtitle">Corporate Identity Program</p>\n        <div class="meta">\n'
            '            <div class="meta-item">\n                <div class="meta-label">Industry</div>\n '
            '               <div class="meta-value">'
            f"{industry_info.get('Industry', industry.title())}"
            '</div>\n            </div>\n            <div class="meta-item">\n                <div class="me'
            'ta-label">Style</div>\n                <div class="meta-value">'
            f"{style_info.get('Style Name', 'Corporate')}"
            '</div>\n            </div>\n            <div class="meta-item">\n                <div class="me'
            'ta-label">Mood</div>\n                <div class="meta-value">'
            f"{style_info.get('Mood', 'Professional')}"
            '</div>\n            </div>\n            <div class="meta-item">\n                <div class="me'
            'ta-label">Deliverables</div>\n                <div class="meta-value">'
            f'{len(images)}'
            ' Items</div>\n            </div>\n        </div>\n    </section>\n\n    <section class="section">'
            '\n        <h2 class="section-title">Brand Applications</h2>\n        <p class="section-subtitl'
            'e">\n            Comprehensive identity system designed to maintain consistency\n            a'
            'cross all brand touchpoints and communications.\n        </p>\n'
        )
    ]

    # Add each deliverable
    for i, image_path in enumerate(images):
        info = get_deliverable_info(image_path.stem)
        img_base64 = get_image_base64(image_path)

        if img_base64:
            img_src = f"data:image/png;base64,{img_base64}"
        else:
            img_src = str(image_path)

        html_parts.append(
            (
                '\n        <div class="deliverable">\n            <div class="deliverable-image">\n         '
                '       <img src="'
                f'{img_src}'
                '" alt="'
                f"{info['title']}"
                '" loading="lazy">\n            </div>\n            <div class="deliverable-content">\n     '
                '           <h3 class="deliverable-title">'
                f"{info['title']}"
                '</h3>\n                <p class="deliverable-concept">'
                f"{info['concept']}"
                '</p>\n                <p class="deliverable-purpose">'
                f"{info['purpose']}"
                '</p>\n                <span class="deliverable-specs">'
                f"{info['specs']}"
                '</span>\n            </div>\n        </div>\n'
            )
        )

    # Close HTML
    html_parts.append(
        (
            '\n    </section>\n\n    <footer class="footer">\n        <p><strong>'
            f'{brand_name}'
            '</strong> Corporate Identity Program</p>\n        <p>Generated on '
            f"{datetime.now().strftime('%B %d, %Y')}"
            '</p>\n        <p style="margin-top: 1rem; font-size: 0.8rem;">Powered by CIP Design Skill</p>'
            '\n    </footer>\n</body>\n</html>\n'
        )
    )

    html_content = "".join(html_parts)

    # Save HTML
    output_path = output_path or images_dir / f"{brand_name.lower().replace(' ', '-')}-cip-presentation.html"
    output_path = Path(output_path)

    with open(output_path, "w", encoding="utf-8") as f:
        f.write(html_content)

    print(f"✅ HTML presentation generated: {output_path}")
    return str(output_path)


def main():
    parser = argparse.ArgumentParser(
        description="Generate HTML presentation from CIP mockups",
        formatter_class=argparse.RawDescriptionHelpFormatter,
        epilog=(
            (
                '\nExamples:\n  # Generate HTML from CIP images directory\n  python render-html.py --bra'
                'nd "TopGroup" --industry "consulting" --images ./topgroup-cip\n\n  # Specify output pa'
                'th\n  python render-html.py --brand "TopGroup" --industry "consulting" --images ./cip'
                ' --output presentation.html\n        '
            )
        ),
    )

    parser.add_argument("--brand", "-b", required=True, help="Brand name")
    parser.add_argument("--industry", "-i", default="technology", help="Industry type")
    parser.add_argument("--style", "-s", help="Design style")
    parser.add_argument("--images", required=True, help="Directory containing CIP mockup images")
    parser.add_argument("--output", "-o", help="Output HTML file path")

    args = parser.parse_args()

    generate_html(
        brand_name=args.brand, industry=args.industry, images_dir=args.images, output_path=args.output, style=args.style
    )


if __name__ == "__main__":
    main()
