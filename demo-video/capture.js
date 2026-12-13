window.CAPTURE = {
  "initialize": {
    "protocolVersion": "2025-06-18",
    "capabilities": {
      "logging": {},
      "tools": {}
    },
    "serverInfo": {
      "name": "policy-admin",
      "version": "1.0.0"
    },
    "instructions": "Tools for a fictional insurance policy administration system. If the user gives a customer name rather than a policy number, call SearchPolicies first. Always confirm details with the user before calling FileClaim or CancelPolicy."
  },
  "tools": [
    {
      "name": "SearchPolicies",
      "description": "Search insurance policies by policyholder name, status or product. Returns a short summary per policy. Use this to find a policy number when you only know the customer's name, then call GetPolicy for full details. All filters are optional.",
      "inputSchema": {
        "type": "object",
        "properties": {
          "holderName": {
            "description": "Part of the policyholder's name, case-insensitive, e.g. \"hart\" or \"bakery\".",
            "type": [
              "string",
              "null"
            ],
            "default": null
          },
          "status": {
            "description": "One of: Active, Lapsed, Cancelled.",
            "type": [
              "string",
              "null"
            ],
            "default": null
          },
          "product": {
            "description": "One of: Home, Motor, CommercialProperty, Travel.",
            "type": [
              "string",
              "null"
            ],
            "default": null
          }
        }
      },
      "annotations": {
        "idempotentHint": true,
        "readOnlyHint": true
      }
    },
    {
      "name": "GetPolicy",
      "description": "Get full details of one policy: cover (sum insured, premium, excess, currency), dates, status, policyholder, and every claim on it.",
      "inputSchema": {
        "type": "object",
        "properties": {
          "policyNumber": {
            "description": "Policy number, e.g. HOM-100234 (format PRODUCT-6DIGITS). Not the customer's name.",
            "type": "string"
          }
        },
        "required": [
          "policyNumber"
        ]
      },
      "annotations": {
        "idempotentHint": true,
        "readOnlyHint": true
      }
    },
    {
      "name": "FileClaim",
      "description": "File a new claim (first notification of loss) on an Active policy. The loss date must be within the policy period and not in the future. Each call creates a new claim, so confirm the details with the user first and don't retry a call that succeeded.",
      "inputSchema": {
        "type": "object",
        "properties": {
          "policyNumber": {
            "description": "Policy number, e.g. HOM-100234.",
            "type": "string"
          },
          "lossDate": {
            "description": "Date the loss happened, YYYY-MM-DD.",
            "type": "string"
          },
          "description": {
            "description": "What happened, in plain English (at least 10 characters).",
            "type": "string"
          },
          "estimatedAmount": {
            "description": "Estimated cost of the loss in the policy currency, e.g. 1250.00.",
            "type": "number"
          }
        },
        "required": [
          "policyNumber",
          "lossDate",
          "description",
          "estimatedAmount"
        ]
      },
      "annotations": {
        "destructiveHint": false,
        "idempotentHint": false,
        "readOnlyHint": false
      }
    },
    {
      "name": "CancelPolicy",
      "description": "IRREVERSIBLE. Cancel an Active policy from an effective date and return the pro-rata premium refund. Only call this after the user has explicitly confirmed the policy number, effective date and reason.",
      "inputSchema": {
        "type": "object",
        "properties": {
          "policyNumber": {
            "description": "Policy number, e.g. MOT-200871.",
            "type": "string"
          },
          "effectiveDate": {
            "description": "Date cancellation takes effect, YYYY-MM-DD. Today or later, on or before expiry.",
            "type": "string"
          },
          "reason": {
            "description": "Why the policy is being cancelled, e.g. \"Vehicle sold\".",
            "type": "string"
          }
        },
        "required": [
          "policyNumber",
          "effectiveDate",
          "reason"
        ]
      },
      "annotations": {
        "destructiveHint": true,
        "idempotentHint": false,
        "readOnlyHint": false
      }
    }
  ],
  "scenarios": [
    {
      "id": "q1",
      "calls": [
        {
          "tool": "SearchPolicies",
          "arguments": {
            "holderName": "Amelia Hart"
          },
          "isError": false,
          "text": "[{\"policyNumber\":\"HOM-100234\",\"policyholderName\":\"Amelia Hart\",\"product\":\"Home\",\"status\":\"Active\",\"inceptionDate\":\"2026-03-01\",\"expiryDate\":\"2027-02-28\"},{\"policyNumber\":\"MOT-200871\",\"policyholderName\":\"Amelia Hart\",\"product\":\"Motor\",\"status\":\"Active\",\"inceptionDate\":\"2026-06-15\",\"expiryDate\":\"2027-06-14\"}]"
        }
      ]
    },
    {
      "id": "q2",
      "calls": [
        {
          "tool": "SearchPolicies",
          "arguments": {
            "holderName": "Northgate"
          },
          "isError": false,
          "text": "[{\"policyNumber\":\"COM-300045\",\"policyholderName\":\"Northgate Bakery Ltd\",\"product\":\"CommercialProperty\",\"status\":\"Active\",\"inceptionDate\":\"2026-04-01\",\"expiryDate\":\"2027-03-31\"}]"
        },
        {
          "tool": "GetPolicy",
          "arguments": {
            "policyNumber": "COM-300045"
          },
          "isError": false,
          "text": "{\"policyNumber\":\"COM-300045\",\"policyholderName\":\"Northgate Bakery Ltd\",\"postcode\":\"LS2 7EY\",\"product\":\"CommercialProperty\",\"status\":\"Active\",\"inceptionDate\":\"2026-04-01\",\"expiryDate\":\"2027-03-31\",\"sumInsured\":1200000.0,\"annualPremium\":4850.0,\"excess\":2500.0,\"currency\":\"GBP\",\"cancellationDate\":null,\"cancellationReason\":null,\"claims\":[{\"claimNumber\":\"CLM-900145\",\"lossDate\":\"2026-10-18\",\"reportedDate\":\"2026-10-19\",\"description\":\"Oven fire damaged kitchen extraction system\",\"estimatedAmount\":38000.0,\"status\":\"Open\"}]}"
        }
      ]
    },
    {
      "id": "q3",
      "calls": [
        {
          "tool": "SearchPolicies",
          "arguments": {
            "product": "Home",
            "holderName": "Rahul Mehta"
          },
          "isError": false,
          "text": "[{\"policyNumber\":\"HOM-100512\",\"policyholderName\":\"Rahul Mehta\",\"product\":\"Home\",\"status\":\"Lapsed\",\"inceptionDate\":\"2025-01-10\",\"expiryDate\":\"2026-01-09\"}]"
        },
        {
          "tool": "FileClaim",
          "arguments": {
            "estimatedAmount": 900,
            "lossDate": "2026-11-27",
            "description": "Burst pipe in the kitchen",
            "policyNumber": "HOM-100512"
          },
          "isError": true,
          "text": "An error occurred invoking 'FileClaim': Policy API returned 409 Conflict: {\"type\":\"https://tools.ietf.org/html/rfc9110#section-15.5.10\",\"title\":\"Conflict\",\"status\":409,\"detail\":\"Policy HOM-100512 is Lapsed; claims can only be filed on Active policies.\",\"traceId\":\"00-34b4ae84b84920278a825fe573b52f0b-eee32e76c4e4e4b7-00\"}"
        }
      ]
    },
    {
      "id": "q4",
      "calls": [
        {
          "tool": "SearchPolicies",
          "arguments": {
            "product": "Home",
            "holderName": "Amelia Hart"
          },
          "isError": false,
          "text": "[{\"policyNumber\":\"HOM-100234\",\"policyholderName\":\"Amelia Hart\",\"product\":\"Home\",\"status\":\"Active\",\"inceptionDate\":\"2026-03-01\",\"expiryDate\":\"2027-02-28\"}]"
        },
        {
          "tool": "FileClaim",
          "arguments": {
            "estimatedAmount": 1850,
            "lossDate": "2026-11-24",
            "description": "Storm damage to the roof",
            "policyNumber": "HOM-100234"
          },
          "isError": false,
          "text": "{\"claimNumber\":\"CLM-900202\",\"lossDate\":\"2026-11-24\",\"reportedDate\":\"2026-11-28\",\"description\":\"Storm damage to the roof\",\"estimatedAmount\":1850,\"status\":\"Open\"}"
        }
      ]
    },
    {
      "id": "q5",
      "calls": [
        {
          "tool": "SearchPolicies",
          "arguments": {
            "product": "Motor",
            "holderName": "Siobhan O'Neill"
          },
          "isError": false,
          "text": "[{\"policyNumber\":\"MOT-200990\",\"policyholderName\":\"Siobhan O'Neill\",\"product\":\"Motor\",\"status\":\"Active\",\"inceptionDate\":\"2026-02-20\",\"expiryDate\":\"2027-02-19\"}]"
        },
        {
          "tool": "CancelPolicy",
          "arguments": {
            "reason": "Vehicle sold",
            "effectiveDate": "2026-11-30",
            "policyNumber": "MOT-200990"
          },
          "isError": false,
          "text": "{\"policyNumber\":\"MOT-200990\",\"status\":\"Cancelled\",\"effectiveDate\":\"2026-11-30\",\"refundAmount\":164.66,\"currency\":\"GBP\"}"
        }
      ]
    }
  ]
}
;
