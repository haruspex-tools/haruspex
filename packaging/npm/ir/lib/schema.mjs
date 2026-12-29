// Written by packaging/npm/generate-ir.mjs from https://haruspex.tools/schemas/ir/0.49.schema.json. Don't edit it.
/** @type {import("./check.mjs").Schema} */
export const schema = /** @type {any} */ ({
 "$id": "https://haruspex.tools/schemas/ir/0.49.schema.json",
 "type": "object",
 "properties": {
  "irVersion": {
   "enum": [
    "0.46",
    "0.47",
    "0.48",
    "0.49"
   ]
  },
  "source": {
   "type": "object",
   "properties": {
    "dialect": {
     "type": "string"
    },
    "writtenBy": {
     "$ref": "#/$defs/build"
    },
    "path": {
     "type": "string"
    },
    "paths": {
     "type": "array",
     "minItems": 2,
     "uniqueItems": true,
     "items": {
      "type": "string",
      "minLength": 1
     }
    },
    "package": {
     "type": "string"
    },
    "sha256": {
     "type": "string",
     "pattern": "^[0-9a-f]{64}$"
    },
    "references": {
     "type": "array",
     "minItems": 1,
     "items": {
      "$ref": "#/$defs/packageReference"
     }
    },
    "builds": {
     "type": "array",
     "minItems": 1,
     "uniqueItems": true,
     "items": {
      "type": "string"
     }
    },
    "compatibilityLevel": {
     "type": "integer",
     "minimum": 1,
     "maximum": 2147483647
    },
    "collation": {
     "type": "string",
     "minLength": 1
    },
    "assumptions": {
     "type": "array",
     "minItems": 1,
     "uniqueItems": true,
     "items": {
      "type": "string",
      "minLength": 1
     }
    },
    "session": {
     "type": "object",
     "minProperties": 1,
     "additionalProperties": {
      "type": "boolean"
     }
    },
    "files": {
     "type": "object",
     "minProperties": 1,
     "additionalProperties": {
      "type": "string",
      "pattern": "^[0-9a-f]{64}$"
     }
    },
    "baseline": {
     "type": "object",
     "properties": {
      "dialect": {
       "type": "string"
      },
      "writtenBy": {
       "$ref": "#/$defs/build"
      },
      "path": {
       "type": "string"
      },
      "paths": {
       "type": "array",
       "minItems": 2,
       "uniqueItems": true,
       "items": {
        "type": "string",
        "minLength": 1
       }
      },
      "package": {
       "type": "string"
      },
      "sha256": {
       "type": "string",
       "pattern": "^[0-9a-f]{64}$"
      },
      "references": {
       "type": "array",
       "minItems": 1,
       "items": {
        "$ref": "#/$defs/packageReference"
       }
      },
      "builds": {
       "type": "array",
       "minItems": 1,
       "uniqueItems": true,
       "items": {
        "type": "string"
       }
      },
      "compatibilityLevel": {
       "type": "integer",
       "minimum": 1,
       "maximum": 2147483647
      },
      "collation": {
       "type": "string",
       "minLength": 1
      },
      "assumptions": {
       "type": "array",
       "minItems": 1,
       "uniqueItems": true,
       "items": {
        "type": "string",
        "minLength": 1
       }
      },
      "session": {
       "type": "object",
       "minProperties": 1,
       "additionalProperties": {
        "type": "boolean"
       }
      },
      "files": {
       "type": "object",
       "minProperties": 1,
       "additionalProperties": {
        "type": "string",
        "pattern": "^[0-9a-f]{64}$"
       }
      }
     },
     "required": [
      "dialect"
     ],
     "additionalProperties": false,
     "dependentRequired": {
      "package": [
       "sha256"
      ],
      "sha256": [
       "package"
      ]
     },
     "not": {
      "type": "object",
      "properties": {
       "path": true,
       "paths": true
      },
      "required": [
       "path",
       "paths"
      ]
     }
    }
   },
   "required": [
    "dialect"
   ],
   "additionalProperties": false,
   "dependentRequired": {
    "package": [
     "sha256"
    ],
    "sha256": [
     "package"
    ]
   },
   "not": {
    "type": "object",
    "properties": {
     "path": true,
     "paths": true
    },
    "required": [
     "path",
     "paths"
    ]
   }
  },
  "objects": {
   "type": "array",
   "items": {
    "$ref": "#/$defs/object"
   }
  },
  "types": {
   "type": "object",
   "additionalProperties": {
    "$ref": "#/$defs/objectType"
   }
  },
  "tableTypes": {
   "type": "object",
   "minProperties": 1,
   "additionalProperties": {
    "$ref": "#/$defs/tableType"
   }
  },
  "xmlSchemaCollections": {
   "type": "object",
   "minProperties": 1,
   "additionalProperties": {
    "$ref": "#/$defs/xmlSchemaCollection"
   }
  },
  "clrTypes": {
   "type": "object",
   "minProperties": 1,
   "additionalProperties": {
    "$ref": "#/$defs/clrType"
   }
  },
  "assemblies": {
   "type": "object",
   "minProperties": 1,
   "additionalProperties": {
    "$ref": "#/$defs/assembly"
   }
  },
  "declarations": {
   "$ref": "#/$defs/declarations"
  },
  "unknowns": {
   "type": "array",
   "items": {
    "$ref": "#/$defs/unknown"
   }
  },
  "overrides": {
   "type": "array",
   "items": {
    "$ref": "#/$defs/override"
   }
  },
  "folds": {
   "type": "object",
   "additionalProperties": {
    "$ref": "#/$defs/fold"
   }
  }
 },
 "required": [
  "irVersion",
  "source",
  "objects",
  "types",
  "unknowns",
  "overrides",
  "folds"
 ],
 "dependentRequired": {
  "clrTypes": [
   "assemblies"
  ],
  "assemblies": [
   "clrTypes"
  ]
 },
 "additionalProperties": false,
 "anyOf": [
  {
   "type": "object",
   "properties": {
    "source": {
     "type": "object",
     "not": {
      "type": "object",
      "properties": {
       "baseline": true
      },
      "required": [
       "baseline"
      ]
     },
     "anyOf": [
      {
       "type": "object",
       "properties": {
        "writtenBy": true
       },
       "required": [
        "writtenBy"
       ]
      },
      {
       "not": {
        "type": "object",
        "properties": {
         "baseline": {
          "type": "object",
          "properties": {
           "writtenBy": true
          },
          "required": [
           "writtenBy"
          ]
         }
        },
        "required": [
         "baseline"
        ]
       }
      }
     ]
    },
    "types": {
     "type": "object",
     "additionalProperties": {
      "type": "object",
      "properties": {
       "fields": {
        "type": "array",
        "items": {
         "type": "object",
         "not": {
          "type": "object",
          "properties": {
           "sides": true
          },
          "required": [
           "sides"
          ]
         },
         "properties": {
          "nullableBecause": {
           "type": "array",
           "items": {
            "type": "object",
            "properties": {
             "rule": {
              "not": {
               "const": "not-in-both"
              }
             }
            }
           }
          }
         }
        }
       }
      }
     }
    },
    "objects": {
     "type": "array",
     "items": {
      "type": "object",
      "properties": {
       "results": {
        "anyOf": [
         {
          "type": "null"
         },
         {
          "type": "array",
          "items": {
           "type": "object",
           "properties": {
            "missingBecause": {
             "type": "array",
             "items": {
              "type": "object",
              "properties": {
               "rule": {
                "not": {
                 "const": "not-in-both"
                }
               }
              }
             }
            }
           }
          }
         }
        ]
       }
      }
     }
    }
   }
  },
  {
   "type": "object",
   "properties": {
    "source": {
     "type": "object",
     "required": [
      "baseline"
     ],
     "anyOf": [
      {
       "type": "object",
       "properties": {
        "writtenBy": true
       },
       "required": [
        "writtenBy"
       ]
      },
      {
       "not": {
        "type": "object",
        "properties": {
         "baseline": {
          "type": "object",
          "properties": {
           "writtenBy": true
          },
          "required": [
           "writtenBy"
          ]
         }
        },
        "required": [
         "baseline"
        ]
       }
      }
     ]
    }
   }
  }
 ],
 "allOf": [
  {
   "if": {
    "type": "object",
    "properties": {
     "irVersion": {
      "const": "0.46"
     }
    },
    "required": [
     "irVersion"
    ]
   },
   "then": {
    "allOf": [
     {
      "type": "object",
      "properties": {
       "types": {
        "type": "object",
        "additionalProperties": {
         "type": "object",
         "properties": {
          "fields": {
           "type": "array",
           "items": {
            "type": "object",
            "properties": {
             "sides": {
              "type": "object",
              "additionalProperties": {
               "type": "object",
               "properties": {
                "presence": {
                 "not": {
                  "const": "optional"
                 }
                }
               }
              }
             }
            }
           }
          }
         }
        }
       }
      }
     },
     {
      "type": "object",
      "not": {
       "type": "object",
       "anyOf": [
        {
         "type": "object",
         "properties": {
          "xmlSchemaCollections": true
         },
         "required": [
          "xmlSchemaCollections"
         ]
        },
        {
         "type": "object",
         "properties": {
          "clrTypes": true
         },
         "required": [
          "clrTypes"
         ]
        },
        {
         "type": "object",
         "properties": {
          "assemblies": true
         },
         "required": [
          "assemblies"
         ]
        }
       ]
      }
     },
     {
      "type": "object",
      "properties": {
       "objects": {
        "type": "array",
        "items": {
         "type": "object",
         "properties": {
          "parameters": {
           "type": "array",
           "items": {
            "type": "object",
            "not": {
             "type": "object",
             "anyOf": [
              {
               "type": "object",
               "properties": {
                "inferredContent": true
               },
               "required": [
                "inferredContent"
               ]
              },
              {
               "type": "object",
               "properties": {
                "contentNotInferred": true
               },
               "required": [
                "contentNotInferred"
               ]
              }
             ]
            }
           }
          }
         }
        }
       },
       "types": {
        "type": "object",
        "additionalProperties": {
         "type": "object",
         "properties": {
          "fields": {
           "type": "array",
           "items": {
            "type": "object",
            "not": {
             "type": "object",
             "anyOf": [
              {
               "type": "object",
               "properties": {
                "mayBeRequired": true
               },
               "required": [
                "mayBeRequired"
               ]
              },
              {
               "type": "object",
               "properties": {
                "reads": true
               },
               "required": [
                "reads"
               ]
              }
             ]
            }
           }
          }
         }
        }
       }
      }
     },
     {
      "type": "object",
      "properties": {
       "objects": {
        "type": "array",
        "items": {
         "type": "object",
         "properties": {
          "parameters": {
           "type": "array",
           "items": {
            "type": "object",
            "properties": {
             "type": {
              "$ref": "#/$defs/noWholeOrStep"
             },
             "content": {
              "$ref": "#/$defs/noWholeOrStep"
             },
             "inferredContent": {
              "$ref": "#/$defs/noWholeOrStep"
             }
            }
           }
          },
          "results": {
           "anyOf": [
            {
             "type": "null"
            },
            {
             "type": "array",
             "items": {
              "type": "object",
              "properties": {
               "type": {
                "$ref": "#/$defs/noWholeOrStep"
               }
              }
             }
            }
           ]
          }
         }
        }
       },
       "types": {
        "type": "object",
        "additionalProperties": {
         "type": "object",
         "properties": {
          "fields": {
           "type": "array",
           "items": {
            "type": "object",
            "properties": {
             "type": {
              "$ref": "#/$defs/noWholeOrStep"
             }
            }
           }
          }
         }
        }
       },
       "tableTypes": {
        "type": "object",
        "additionalProperties": {
         "type": "object",
         "properties": {
          "columns": {
           "type": "array",
           "items": {
            "type": "object",
            "properties": {
             "type": {
              "$ref": "#/$defs/noWholeOrStep"
             }
            }
           }
          }
         }
        }
       }
      }
     },
     {
      "type": "object",
      "properties": {
       "tableTypes": {
        "type": "object",
        "additionalProperties": {
         "type": "object",
         "properties": {
          "columns": {
           "type": "array",
           "items": {
            "type": "object",
            "properties": {
             "type": {
              "not": {
               "type": "object",
               "properties": {
                "kind": {
                 "const": "json-text"
                }
               },
               "required": [
                "kind"
               ]
              }
             }
            }
           }
          }
         }
        }
       }
      }
     },
     {
      "type": "object",
      "properties": {
       "source": {
        "type": "object",
        "not": {
         "type": "object",
         "anyOf": [
          {
           "type": "object",
           "properties": {
            "compatibilityLevel": true
           },
           "required": [
            "compatibilityLevel"
           ]
          },
          {
           "type": "object",
           "properties": {
            "collation": true
           },
           "required": [
            "collation"
           ]
          },
          {
           "type": "object",
           "properties": {
            "assumptions": true
           },
           "required": [
            "assumptions"
           ]
          }
         ]
        },
        "properties": {
         "baseline": {
          "type": "object",
          "not": {
           "type": "object",
           "anyOf": [
            {
             "type": "object",
             "properties": {
              "compatibilityLevel": true
             },
             "required": [
              "compatibilityLevel"
             ]
            },
            {
             "type": "object",
             "properties": {
              "collation": true
             },
             "required": [
              "collation"
             ]
            },
            {
             "type": "object",
             "properties": {
              "assumptions": true
             },
             "required": [
              "assumptions"
             ]
            }
           ]
          }
         }
        }
       }
      }
     },
     {
      "$ref": "#/$defs/noNewNullRule"
     },
     {
      "$ref": "#/$defs/noRefused"
     }
    ]
   }
  },
  {
   "if": {
    "type": "object",
    "properties": {
     "irVersion": {
      "const": "0.47"
     }
    },
    "required": [
     "irVersion"
    ]
   },
   "then": {
    "allOf": [
     {
      "not": {
       "type": "object",
       "properties": {
        "types": {
         "type": "object",
         "additionalProperties": {
          "type": "object",
          "properties": {
           "fields": {
            "type": "array",
            "items": {
             "type": "object",
             "properties": {
              "sides": {
               "type": "object",
               "additionalProperties": {
                "type": "object",
                "properties": {
                 "presence": {
                  "not": {
                   "const": "optional"
                  }
                 }
                }
               }
              }
             }
            }
           }
          }
         }
        }
       }
      }
     },
     {
      "type": "object",
      "not": {
       "type": "object",
       "anyOf": [
        {
         "type": "object",
         "properties": {
          "xmlSchemaCollections": true
         },
         "required": [
          "xmlSchemaCollections"
         ]
        },
        {
         "type": "object",
         "properties": {
          "clrTypes": true
         },
         "required": [
          "clrTypes"
         ]
        },
        {
         "type": "object",
         "properties": {
          "assemblies": true
         },
         "required": [
          "assemblies"
         ]
        }
       ]
      }
     },
     {
      "type": "object",
      "properties": {
       "objects": {
        "type": "array",
        "items": {
         "type": "object",
         "properties": {
          "parameters": {
           "type": "array",
           "items": {
            "type": "object",
            "not": {
             "type": "object",
             "anyOf": [
              {
               "type": "object",
               "properties": {
                "inferredContent": true
               },
               "required": [
                "inferredContent"
               ]
              },
              {
               "type": "object",
               "properties": {
                "contentNotInferred": true
               },
               "required": [
                "contentNotInferred"
               ]
              }
             ]
            }
           }
          }
         }
        }
       },
       "types": {
        "type": "object",
        "additionalProperties": {
         "type": "object",
         "properties": {
          "fields": {
           "type": "array",
           "items": {
            "type": "object",
            "not": {
             "type": "object",
             "anyOf": [
              {
               "type": "object",
               "properties": {
                "mayBeRequired": true
               },
               "required": [
                "mayBeRequired"
               ]
              },
              {
               "type": "object",
               "properties": {
                "reads": true
               },
               "required": [
                "reads"
               ]
              }
             ]
            }
           }
          }
         }
        }
       }
      }
     },
     {
      "type": "object",
      "properties": {
       "objects": {
        "type": "array",
        "items": {
         "type": "object",
         "properties": {
          "parameters": {
           "type": "array",
           "items": {
            "type": "object",
            "properties": {
             "type": {
              "$ref": "#/$defs/noWholeOrStep"
             },
             "content": {
              "$ref": "#/$defs/noWholeOrStep"
             },
             "inferredContent": {
              "$ref": "#/$defs/noWholeOrStep"
             }
            }
           }
          },
          "results": {
           "anyOf": [
            {
             "type": "null"
            },
            {
             "type": "array",
             "items": {
              "type": "object",
              "properties": {
               "type": {
                "$ref": "#/$defs/noWholeOrStep"
               }
              }
             }
            }
           ]
          }
         }
        }
       },
       "types": {
        "type": "object",
        "additionalProperties": {
         "type": "object",
         "properties": {
          "fields": {
           "type": "array",
           "items": {
            "type": "object",
            "properties": {
             "type": {
              "$ref": "#/$defs/noWholeOrStep"
             }
            }
           }
          }
         }
        }
       },
       "tableTypes": {
        "type": "object",
        "additionalProperties": {
         "type": "object",
         "properties": {
          "columns": {
           "type": "array",
           "items": {
            "type": "object",
            "properties": {
             "type": {
              "$ref": "#/$defs/noWholeOrStep"
             }
            }
           }
          }
         }
        }
       }
      }
     },
     {
      "type": "object",
      "properties": {
       "tableTypes": {
        "type": "object",
        "additionalProperties": {
         "type": "object",
         "properties": {
          "columns": {
           "type": "array",
           "items": {
            "type": "object",
            "properties": {
             "type": {
              "not": {
               "type": "object",
               "properties": {
                "kind": {
                 "const": "json-text"
                }
               },
               "required": [
                "kind"
               ]
              }
             }
            }
           }
          }
         }
        }
       }
      }
     },
     {
      "type": "object",
      "properties": {
       "source": {
        "type": "object",
        "not": {
         "type": "object",
         "anyOf": [
          {
           "type": "object",
           "properties": {
            "compatibilityLevel": true
           },
           "required": [
            "compatibilityLevel"
           ]
          },
          {
           "type": "object",
           "properties": {
            "collation": true
           },
           "required": [
            "collation"
           ]
          },
          {
           "type": "object",
           "properties": {
            "assumptions": true
           },
           "required": [
            "assumptions"
           ]
          }
         ]
        },
        "properties": {
         "baseline": {
          "type": "object",
          "not": {
           "type": "object",
           "anyOf": [
            {
             "type": "object",
             "properties": {
              "compatibilityLevel": true
             },
             "required": [
              "compatibilityLevel"
             ]
            },
            {
             "type": "object",
             "properties": {
              "collation": true
             },
             "required": [
              "collation"
             ]
            },
            {
             "type": "object",
             "properties": {
              "assumptions": true
             },
             "required": [
              "assumptions"
             ]
            }
           ]
          }
         }
        }
       }
      }
     },
     {
      "$ref": "#/$defs/noNewNullRule"
     },
     {
      "$ref": "#/$defs/noRefused"
     }
    ]
   }
  },
  {
   "if": {
    "type": "object",
    "properties": {
     "irVersion": {
      "const": "0.48"
     }
    },
    "required": [
     "irVersion"
    ]
   },
   "then": {
    "allOf": [
     {
      "not": {
       "type": "object",
       "not": {
        "type": "object",
        "anyOf": [
         {
          "type": "object",
          "properties": {
           "xmlSchemaCollections": true
          },
          "required": [
           "xmlSchemaCollections"
          ]
         },
         {
          "type": "object",
          "properties": {
           "clrTypes": true
          },
          "required": [
           "clrTypes"
          ]
         },
         {
          "type": "object",
          "properties": {
           "assemblies": true
          },
          "required": [
           "assemblies"
          ]
         }
        ]
       }
      }
     },
     {
      "type": "object",
      "properties": {
       "objects": {
        "type": "array",
        "items": {
         "type": "object",
         "properties": {
          "parameters": {
           "type": "array",
           "items": {
            "type": "object",
            "not": {
             "type": "object",
             "anyOf": [
              {
               "type": "object",
               "properties": {
                "inferredContent": true
               },
               "required": [
                "inferredContent"
               ]
              },
              {
               "type": "object",
               "properties": {
                "contentNotInferred": true
               },
               "required": [
                "contentNotInferred"
               ]
              }
             ]
            }
           }
          }
         }
        }
       },
       "types": {
        "type": "object",
        "additionalProperties": {
         "type": "object",
         "properties": {
          "fields": {
           "type": "array",
           "items": {
            "type": "object",
            "not": {
             "type": "object",
             "anyOf": [
              {
               "type": "object",
               "properties": {
                "mayBeRequired": true
               },
               "required": [
                "mayBeRequired"
               ]
              },
              {
               "type": "object",
               "properties": {
                "reads": true
               },
               "required": [
                "reads"
               ]
              }
             ]
            }
           }
          }
         }
        }
       }
      }
     },
     {
      "type": "object",
      "properties": {
       "objects": {
        "type": "array",
        "items": {
         "type": "object",
         "properties": {
          "parameters": {
           "type": "array",
           "items": {
            "type": "object",
            "properties": {
             "type": {
              "$ref": "#/$defs/noWholeOrStep"
             },
             "content": {
              "$ref": "#/$defs/noWholeOrStep"
             },
             "inferredContent": {
              "$ref": "#/$defs/noWholeOrStep"
             }
            }
           }
          },
          "results": {
           "anyOf": [
            {
             "type": "null"
            },
            {
             "type": "array",
             "items": {
              "type": "object",
              "properties": {
               "type": {
                "$ref": "#/$defs/noWholeOrStep"
               }
              }
             }
            }
           ]
          }
         }
        }
       },
       "types": {
        "type": "object",
        "additionalProperties": {
         "type": "object",
         "properties": {
          "fields": {
           "type": "array",
           "items": {
            "type": "object",
            "properties": {
             "type": {
              "$ref": "#/$defs/noWholeOrStep"
             }
            }
           }
          }
         }
        }
       },
       "tableTypes": {
        "type": "object",
        "additionalProperties": {
         "type": "object",
         "properties": {
          "columns": {
           "type": "array",
           "items": {
            "type": "object",
            "properties": {
             "type": {
              "$ref": "#/$defs/noWholeOrStep"
             }
            }
           }
          }
         }
        }
       }
      }
     },
     {
      "type": "object",
      "properties": {
       "tableTypes": {
        "type": "object",
        "additionalProperties": {
         "type": "object",
         "properties": {
          "columns": {
           "type": "array",
           "items": {
            "type": "object",
            "properties": {
             "type": {
              "not": {
               "type": "object",
               "properties": {
                "kind": {
                 "const": "json-text"
                }
               },
               "required": [
                "kind"
               ]
              }
             }
            }
           }
          }
         }
        }
       }
      }
     },
     {
      "type": "object",
      "properties": {
       "source": {
        "type": "object",
        "not": {
         "type": "object",
         "anyOf": [
          {
           "type": "object",
           "properties": {
            "compatibilityLevel": true
           },
           "required": [
            "compatibilityLevel"
           ]
          },
          {
           "type": "object",
           "properties": {
            "collation": true
           },
           "required": [
            "collation"
           ]
          },
          {
           "type": "object",
           "properties": {
            "assumptions": true
           },
           "required": [
            "assumptions"
           ]
          }
         ]
        },
        "properties": {
         "baseline": {
          "type": "object",
          "not": {
           "type": "object",
           "anyOf": [
            {
             "type": "object",
             "properties": {
              "compatibilityLevel": true
             },
             "required": [
              "compatibilityLevel"
             ]
            },
            {
             "type": "object",
             "properties": {
              "collation": true
             },
             "required": [
              "collation"
             ]
            },
            {
             "type": "object",
             "properties": {
              "assumptions": true
             },
             "required": [
              "assumptions"
             ]
            }
           ]
          }
         }
        }
       }
      }
     },
     {
      "$ref": "#/$defs/noNewNullRule"
     },
     {
      "$ref": "#/$defs/noRefused"
     }
    ]
   }
  },
  {
   "if": {
    "type": "object",
    "properties": {
     "irVersion": {
      "const": "0.49"
     }
    },
    "required": [
     "irVersion"
    ]
   },
   "then": {
    "not": {
     "allOf": [
      {
       "type": "object",
       "properties": {
        "objects": {
         "type": "array",
         "items": {
          "type": "object",
          "properties": {
           "parameters": {
            "type": "array",
            "items": {
             "type": "object",
             "not": {
              "type": "object",
              "anyOf": [
               {
                "type": "object",
                "properties": {
                 "inferredContent": true
                },
                "required": [
                 "inferredContent"
                ]
               },
               {
                "type": "object",
                "properties": {
                 "contentNotInferred": true
                },
                "required": [
                 "contentNotInferred"
                ]
               }
              ]
             }
            }
           }
          }
         }
        },
        "types": {
         "type": "object",
         "additionalProperties": {
          "type": "object",
          "properties": {
           "fields": {
            "type": "array",
            "items": {
             "type": "object",
             "not": {
              "type": "object",
              "anyOf": [
               {
                "type": "object",
                "properties": {
                 "mayBeRequired": true
                },
                "required": [
                 "mayBeRequired"
                ]
               },
               {
                "type": "object",
                "properties": {
                 "reads": true
                },
                "required": [
                 "reads"
                ]
               }
              ]
             }
            }
           }
          }
         }
        }
       }
      },
      {
       "type": "object",
       "properties": {
        "objects": {
         "type": "array",
         "items": {
          "type": "object",
          "properties": {
           "parameters": {
            "type": "array",
            "items": {
             "type": "object",
             "properties": {
              "type": {
               "$ref": "#/$defs/noWholeOrStep"
              },
              "content": {
               "$ref": "#/$defs/noWholeOrStep"
              },
              "inferredContent": {
               "$ref": "#/$defs/noWholeOrStep"
              }
             }
            }
           },
           "results": {
            "anyOf": [
             {
              "type": "null"
             },
             {
              "type": "array",
              "items": {
               "type": "object",
               "properties": {
                "type": {
                 "$ref": "#/$defs/noWholeOrStep"
                }
               }
              }
             }
            ]
           }
          }
         }
        },
        "types": {
         "type": "object",
         "additionalProperties": {
          "type": "object",
          "properties": {
           "fields": {
            "type": "array",
            "items": {
             "type": "object",
             "properties": {
              "type": {
               "$ref": "#/$defs/noWholeOrStep"
              }
             }
            }
           }
          }
         }
        },
        "tableTypes": {
         "type": "object",
         "additionalProperties": {
          "type": "object",
          "properties": {
           "columns": {
            "type": "array",
            "items": {
             "type": "object",
             "properties": {
              "type": {
               "$ref": "#/$defs/noWholeOrStep"
              }
             }
            }
           }
          }
         }
        }
       }
      },
      {
       "type": "object",
       "properties": {
        "tableTypes": {
         "type": "object",
         "additionalProperties": {
          "type": "object",
          "properties": {
           "columns": {
            "type": "array",
            "items": {
             "type": "object",
             "properties": {
              "type": {
               "not": {
                "type": "object",
                "properties": {
                 "kind": {
                  "const": "json-text"
                 }
                },
                "required": [
                 "kind"
                ]
               }
              }
             }
            }
           }
          }
         }
        }
       }
      },
      {
       "type": "object",
       "properties": {
        "source": {
         "type": "object",
         "not": {
          "type": "object",
          "anyOf": [
           {
            "type": "object",
            "properties": {
             "compatibilityLevel": true
            },
            "required": [
             "compatibilityLevel"
            ]
           },
           {
            "type": "object",
            "properties": {
             "collation": true
            },
            "required": [
             "collation"
            ]
           },
           {
            "type": "object",
            "properties": {
             "assumptions": true
            },
            "required": [
             "assumptions"
            ]
           }
          ]
         },
         "properties": {
          "baseline": {
           "type": "object",
           "not": {
            "type": "object",
            "anyOf": [
             {
              "type": "object",
              "properties": {
               "compatibilityLevel": true
              },
              "required": [
               "compatibilityLevel"
              ]
             },
             {
              "type": "object",
              "properties": {
               "collation": true
              },
              "required": [
               "collation"
              ]
             },
             {
              "type": "object",
              "properties": {
               "assumptions": true
              },
              "required": [
               "assumptions"
              ]
             }
            ]
           }
          }
         }
        }
       }
      },
      {
       "$ref": "#/$defs/noNewNullRule"
      },
      {
       "$ref": "#/$defs/noRefused"
      }
     ]
    }
   }
  }
 ],
 "$defs": {
  "build": {
   "type": "object",
   "properties": {
    "version": {
     "type": "string",
     "minLength": 1
    },
    "commit": {
     "type": "string",
     "pattern": "^[0-9a-f]{40}([0-9a-f]{24})?$"
    }
   },
   "required": [
    "version"
   ],
   "additionalProperties": false
  },
  "packageReference": {
   "type": "object",
   "properties": {
    "package": {
     "type": "string"
    },
    "sha256": {
     "type": "string",
     "pattern": "^[0-9a-f]{64}$"
    },
    "database": {
     "type": "string"
    }
   },
   "required": [
    "package"
   ],
   "additionalProperties": false
  },
  "object": {
   "type": "object",
   "properties": {
    "id": {
     "type": "string"
    },
    "name": {
     "type": "string"
    },
    "kind": {
     "enum": [
      "procedure",
      "query"
     ]
    },
    "at": {
     "type": "string"
    },
    "description": {
     "type": "string",
     "minLength": 1
    },
    "text": {
     "type": "string"
    },
    "returnsCode": {
     "type": "boolean"
    },
    "parameters": {
     "type": "array",
     "items": {
      "$ref": "#/$defs/parameter"
     }
    },
    "results": {
     "anyOf": [
      {
       "type": "null"
      },
      {
       "type": "array",
       "items": {
        "type": "object",
        "properties": {
         "name": true
        },
        "required": [
         "name"
        ],
        "$ref": "#/$defs/result"
       }
      },
      {
       "type": "array",
       "items": {
        "not": {
         "type": "object",
         "properties": {
          "name": true
         },
         "required": [
          "name"
         ]
        },
        "$ref": "#/$defs/result"
       }
      }
     ]
    }
   },
   "required": [
    "id",
    "name",
    "kind",
    "at",
    "returnsCode",
    "parameters",
    "results"
   ],
   "additionalProperties": false,
   "anyOf": [
    {
     "type": "object",
     "properties": {
      "kind": {
       "const": "query"
      },
      "text": true
     },
     "required": [
      "kind",
      "text"
     ]
    },
    {
     "type": "object",
     "properties": {
      "kind": {
       "not": {
        "const": "query"
       }
      }
     },
     "required": [
      "kind"
     ],
     "not": {
      "type": "object",
      "properties": {
       "text": true
      },
      "required": [
       "text"
      ]
     }
    }
   ]
  },
  "parameter": {
   "type": "object",
   "properties": {
    "name": {
     "type": "string"
    },
    "description": {
     "type": "string",
     "minLength": 1
    },
    "type": {
     "$ref": "#/$defs/type"
    },
    "tableType": {
     "type": "string"
    },
    "xmlSchemaCollection": {
     "type": "string"
    },
    "clrType": {
     "type": "string"
    },
    "content": {
     "$ref": "#/$defs/type"
    },
    "inferredContent": {
     "$ref": "#/$defs/type"
    },
    "contentNotInferred": {
     "$ref": "#/$defs/contentNotInferred"
    },
    "hasDefault": {
     "type": "boolean"
    },
    "output": {
     "type": "boolean"
    },
    "refusesNull": {
     "const": true
    },
    "refusedBy": {
     "type": "array",
     "items": {
      "$ref": "#/$defs/refusal"
     },
     "minItems": 1
    },
    "acceptedBecause": {
     "type": "array",
     "items": {
      "$ref": "#/$defs/acceptedNull"
     },
     "minItems": 1
    },
    "defaultRefused": {
     "const": true
    }
   },
   "required": [
    "name",
    "type",
    "hasDefault",
    "output"
   ],
   "additionalProperties": false,
   "dependentRequired": {
    "refusesNull": [
     "refusedBy"
    ],
    "refusedBy": [
     "refusesNull"
    ],
    "defaultRefused": [
     "refusesNull"
    ]
   },
   "not": {
    "type": "object",
    "properties": {
     "refusesNull": true,
     "acceptedBecause": true
    },
    "required": [
     "refusesNull",
     "acceptedBecause"
    ]
   },
   "dependentSchemas": {
    "defaultRefused": {
     "type": "object",
     "properties": {
      "hasDefault": {
       "const": true
      }
     },
     "required": [
      "hasDefault"
     ]
    },
    "tableType": {
     "type": "object",
     "properties": {
      "output": {
       "const": false
      }
     },
     "not": {
      "type": "object",
      "anyOf": [
       {
        "type": "object",
        "properties": {
         "refusesNull": true
        },
        "required": [
         "refusesNull"
        ]
       },
       {
        "type": "object",
        "properties": {
         "acceptedBecause": true
        },
        "required": [
         "acceptedBecause"
        ]
       },
       {
        "type": "object",
        "properties": {
         "clrType": true
        },
        "required": [
         "clrType"
        ]
       }
      ]
     }
    },
    "xmlSchemaCollection": {
     "type": "object",
     "properties": {
      "type": {
       "type": "object",
       "properties": {
        "kind": {
         "const": "xml"
        },
        "sql": {
         "type": "string",
         "pattern": "^xml\\(.+\\)$"
        }
       },
       "required": [
        "kind",
        "sql"
       ]
      }
     },
     "required": [
      "type"
     ]
    },
    "inferredContent": {
     "type": "object",
     "not": {
      "type": "object",
      "anyOf": [
       {
        "type": "object",
        "properties": {
         "content": true
        },
        "required": [
         "content"
        ]
       },
       {
        "type": "object",
        "properties": {
         "contentNotInferred": true
        },
        "required": [
         "contentNotInferred"
        ]
       }
      ]
     }
    },
    "contentNotInferred": {
     "type": "object",
     "not": {
      "type": "object",
      "properties": {
       "content": true
      },
      "required": [
       "content"
      ]
     }
    },
    "clrType": {
     "type": "object",
     "properties": {
      "type": {
       "$ref": "#/$defs/unknownType"
      }
     },
     "not": {
      "type": "object",
      "properties": {
       "xmlSchemaCollection": true
      },
      "required": [
       "xmlSchemaCollection"
      ]
     }
    }
   },
   "if": {
    "type": "object",
    "properties": {
     "output": {
      "const": true
     }
    },
    "required": [
     "output"
    ]
   },
   "then": {
    "type": "object",
    "not": {
     "type": "object",
     "anyOf": [
      {
       "type": "object",
       "properties": {
        "refusesNull": true
       },
       "required": [
        "refusesNull"
       ]
      },
      {
       "type": "object",
       "properties": {
        "acceptedBecause": true
       },
       "required": [
        "acceptedBecause"
       ]
      }
     ]
    }
   }
  },
  "refusal": {
   "type": "object",
   "properties": {
    "at": {
     "type": "string"
    },
    "error": {
     "type": "string"
    }
   },
   "required": [
    "at",
    "error"
   ],
   "additionalProperties": false
  },
  "acceptedNull": {
   "type": "object",
   "properties": {
    "rule": {
     "const": "null-accepted"
    },
    "at": {
     "type": "string"
    },
    "detail": {
     "type": "string"
    }
   },
   "required": [
    "rule",
    "at"
   ],
   "additionalProperties": false
  },
  "declarations": {
   "type": "object",
   "properties": {
    "columns": {
     "type": "array",
     "minItems": 1,
     "items": {
      "$ref": "#/$defs/columnDeclaration"
     }
    },
    "endpoints": {
     "type": "array",
     "minItems": 1,
     "items": {
      "$ref": "#/$defs/endpointDeclaration"
     }
    },
    "parameters": {
     "type": "array",
     "minItems": 1,
     "items": {
      "$ref": "#/$defs/parameterDeclaration"
     }
    },
    "functions": {
     "type": "array",
     "minItems": 1,
     "items": {
      "$ref": "#/$defs/functionDeclaration"
     }
    }
   },
   "additionalProperties": false,
   "minProperties": 1
  },
  "result": {
   "type": "object",
   "properties": {
    "name": {
     "type": "string",
     "pattern": "^[A-Za-z_$][A-Za-z0-9_$]*$"
    },
    "encoding": {
     "enum": [
      "rowset",
      "json"
     ]
    },
    "type": {
     "$ref": "#/$defs/type"
    },
    "mayBeAbsent": {
     "type": "boolean"
    },
    "absentBecause": {
     "type": "array",
     "items": {
      "$ref": "#/$defs/reason",
      "type": "object",
      "properties": {
       "rule": {
        "enum": [
         "no-rows"
        ]
       }
      }
     },
     "minItems": 1
    },
    "mayBeMissing": {
     "type": "boolean"
    },
    "missingBecause": {
     "type": "array",
     "items": {
      "$ref": "#/$defs/reason",
      "type": "object",
      "properties": {
       "rule": {
        "enum": [
         "not-run",
         "not-in-both",
         "declared"
        ]
       }
      }
     },
     "minItems": 1
    },
    "cardinality": {
     "enum": [
      "many",
      "at-most-one",
      "one"
     ]
    }
   },
   "required": [
    "encoding",
    "type",
    "mayBeAbsent",
    "mayBeMissing",
    "cardinality"
   ],
   "additionalProperties": false,
   "anyOf": [
    {
     "type": "object",
     "properties": {
      "mayBeAbsent": {
       "const": true
      },
      "mayBeMissing": {
       "const": true
      },
      "absentBecause": true,
      "missingBecause": true
     },
     "required": [
      "mayBeAbsent",
      "mayBeMissing",
      "absentBecause",
      "missingBecause"
     ]
    },
    {
     "type": "object",
     "properties": {
      "mayBeAbsent": {
       "const": true
      },
      "mayBeMissing": {
       "const": false
      },
      "absentBecause": true
     },
     "required": [
      "mayBeAbsent",
      "mayBeMissing",
      "absentBecause"
     ],
     "not": {
      "type": "object",
      "properties": {
       "missingBecause": true
      },
      "required": [
       "missingBecause"
      ]
     }
    },
    {
     "type": "object",
     "properties": {
      "mayBeAbsent": {
       "const": false
      },
      "mayBeMissing": {
       "const": true
      },
      "missingBecause": true
     },
     "required": [
      "mayBeAbsent",
      "mayBeMissing",
      "missingBecause"
     ],
     "not": {
      "type": "object",
      "properties": {
       "absentBecause": true
      },
      "required": [
       "absentBecause"
      ]
     }
    },
    {
     "type": "object",
     "properties": {
      "mayBeAbsent": {
       "const": false
      },
      "mayBeMissing": {
       "const": false
      }
     },
     "required": [
      "mayBeAbsent",
      "mayBeMissing"
     ],
     "not": {
      "type": "object",
      "anyOf": [
       {
        "type": "object",
        "properties": {
         "absentBecause": true
        },
        "required": [
         "absentBecause"
        ]
       },
       {
        "type": "object",
        "properties": {
         "missingBecause": true
        },
        "required": [
         "missingBecause"
        ]
       }
      ]
     }
    }
   ],
   "not": {
    "type": "object",
    "properties": {
     "encoding": {
      "const": "rowset"
     },
     "type": {
      "not": {
       "$ref": "#/$defs/rows"
      }
     }
    },
    "required": [
     "encoding",
     "type"
    ]
   }
  },
  "rows": {
   "anyOf": [
    {
     "$ref": "#/$defs/statementRows"
    },
    {
     "type": "object",
     "properties": {
      "kind": {
       "const": "union"
      },
      "variants": {
       "type": "array",
       "items": {
        "$ref": "#/$defs/statementRows"
       }
      }
     },
     "required": [
      "kind",
      "variants"
     ]
    }
   ]
  },
  "statementRows": {
   "anyOf": [
    {
     "type": "object",
     "properties": {
      "kind": {
       "const": "array"
      },
      "items": {
       "anyOf": [
        {
         "$ref": "#/$defs/ref"
        },
        {
         "$ref": "#/$defs/unknownType"
        }
       ]
      }
     },
     "required": [
      "kind",
      "items"
     ]
    },
    {
     "$ref": "#/$defs/unknownType"
    },
    {
     "$ref": "#/$defs/declaredType"
    }
   ]
  },
  "declaredType": {
   "anyOf": [
    {
     "$ref": "#/$defs/import"
    },
    {
     "type": "object",
     "properties": {
      "kind": {
       "const": "array"
      },
      "items": {
       "$ref": "#/$defs/declaredType"
      }
     },
     "required": [
      "kind",
      "items"
     ]
    }
   ]
  },
  "objectType": {
   "type": "object",
   "properties": {
    "kind": {
     "const": "object"
    },
    "recursive": {
     "type": "boolean"
    },
    "nameDeclared": {
     "type": "boolean"
    },
    "open": {
     "type": "boolean"
    },
    "identity": {
     "$ref": "#/$defs/identity"
    },
    "fields": {
     "type": "array",
     "items": {
      "$ref": "#/$defs/field"
     }
    }
   },
   "required": [
    "kind",
    "fields"
   ],
   "additionalProperties": false,
   "if": {
    "type": "object",
    "properties": {
     "identity": {
      "type": "object",
      "properties": {
       "tableType": true
      },
      "required": [
       "tableType"
      ]
     }
    },
    "required": [
     "identity"
    ]
   },
   "then": {
    "type": "object",
    "properties": {
     "fields": {
      "type": "array",
      "items": {
       "type": "object",
       "properties": {
        "type": {
         "anyOf": [
          {
           "$ref": "#/$defs/scalar"
          },
          {
           "$ref": "#/$defs/jsonText"
          }
         ]
        }
       }
      }
     }
    }
   }
  },
  "identity": {
   "type": "object",
   "properties": {
    "procedure": {
     "type": "string"
    },
    "function": {
     "type": "string"
    },
    "query": {
     "type": "string"
    },
    "tableType": {
     "type": "string"
    },
    "path": {
     "type": "string"
    }
   },
   "required": [
    "path"
   ],
   "additionalProperties": false,
   "maxProperties": 2,
   "anyOf": [
    {
     "type": "object",
     "properties": {
      "procedure": true
     },
     "required": [
      "procedure"
     ]
    },
    {
     "type": "object",
     "properties": {
      "function": true
     },
     "required": [
      "function"
     ]
    },
    {
     "type": "object",
     "properties": {
      "query": true
     },
     "required": [
      "query"
     ]
    },
    {
     "type": "object",
     "properties": {
      "tableType": true
     },
     "required": [
      "tableType"
     ]
    }
   ]
  },
  "tableType": {
   "type": "object",
   "properties": {
    "schema": {
     "type": "string"
    },
    "name": {
     "type": "string"
    },
    "at": {
     "type": "string"
    },
    "columns": {
     "type": "array",
     "minItems": 1,
     "items": {
      "$ref": "#/$defs/tableColumn"
     }
    },
    "keys": {
     "type": "array",
     "items": {
      "$ref": "#/$defs/tableKey"
     }
    },
    "checks": {
     "type": "array",
     "items": {
      "type": "string"
     }
    }
   },
   "required": [
    "schema",
    "name",
    "at",
    "columns",
    "keys",
    "checks"
   ],
   "additionalProperties": false
  },
  "tableColumn": {
   "type": "object",
   "properties": {
    "name": {
     "type": "string"
    },
    "sql": {
     "type": "string"
    },
    "type": {
     "anyOf": [
      {
       "$ref": "#/$defs/scalar"
      },
      {
       "$ref": "#/$defs/jsonText"
      }
     ]
    },
    "nullable": {
     "type": "boolean"
    },
    "generated": {
     "enum": [
      "identity",
      "computed",
      "rowversion"
     ]
    },
    "collation": {
     "type": "string"
    },
    "xmlSchemaCollection": {
     "type": "string"
    },
    "clrType": {
     "type": "string"
    }
   },
   "required": [
    "name",
    "nullable"
   ],
   "additionalProperties": false,
   "dependentSchemas": {
    "xmlSchemaCollection": {
     "type": "object",
     "properties": {
      "type": {
       "type": "object",
       "properties": {
        "kind": {
         "const": "xml"
        },
        "sql": {
         "type": "string",
         "pattern": "^xml\\(.+\\)$"
        }
       },
       "required": [
        "kind",
        "sql"
       ]
      }
     },
     "required": [
      "type"
     ]
    },
    "clrType": {
     "type": "object",
     "properties": {
      "sql": {
       "type": "string"
      }
     },
     "required": [
      "sql"
     ],
     "not": {
      "type": "object",
      "anyOf": [
       {
        "type": "object",
        "properties": {
         "type": true
        },
        "required": [
         "type"
        ]
       },
       {
        "type": "object",
        "properties": {
         "xmlSchemaCollection": true
        },
        "required": [
         "xmlSchemaCollection"
        ]
       }
      ]
     }
    }
   },
   "anyOf": [
    {
     "type": "object",
     "properties": {
      "sql": true
     },
     "required": [
      "sql"
     ]
    },
    {
     "properties": {
      "generated": {
       "const": "computed"
      }
     },
     "required": [
      "generated"
     ]
    }
   ]
  },
  "xmlSchemaCollection": {
   "type": "object",
   "properties": {
    "schema": {
     "type": "string"
    },
    "name": {
     "type": "string"
    },
    "at": {
     "type": "string"
    },
    "schemas": {
     "type": "array",
     "minItems": 1,
     "items": {
      "$ref": "#/$defs/xmlSchema"
     }
    }
   },
   "required": [
    "schema",
    "name",
    "at",
    "schemas"
   ],
   "additionalProperties": false
  },
  "contentNotInferred": {
   "type": "object",
   "properties": {
    "because": {
     "enum": [
      "other-use",
      "isjson-test",
      "path-not-read",
      "callee"
     ]
    },
    "detail": {
     "type": "string"
    },
    "at": {
     "type": "string"
    }
   },
   "required": [
    "because",
    "detail",
    "at"
   ],
   "additionalProperties": false
  },
  "xmlSchema": {
   "type": "object",
   "properties": {
    "targetNamespace": {
     "type": "string"
    },
    "sha256": {
     "type": "string",
     "pattern": "^[0-9a-f]{64}$"
    }
   },
   "required": [
    "targetNamespace",
    "sha256"
   ],
   "additionalProperties": false
  },
  "clrType": {
   "type": "object",
   "properties": {
    "schema": {
     "type": "string"
    },
    "name": {
     "type": "string"
    },
    "at": {
     "type": "string"
    },
    "assembly": {
     "type": "string"
    },
    "class": {
     "type": "string"
    }
   },
   "required": [
    "schema",
    "name",
    "at",
    "assembly",
    "class"
   ],
   "additionalProperties": false
  },
  "assembly": {
   "type": "object",
   "properties": {
    "at": {
     "type": "string"
    },
    "version": {
     "type": "string"
    },
    "sha256": {
     "type": "string",
     "pattern": "^[0-9a-f]{64}$"
    },
    "permissionSet": {
     "enum": [
      "safe",
      "external-access",
      "unsafe"
     ]
    },
    "references": {
     "type": "array",
     "items": {
      "type": "string"
     }
    }
   },
   "required": [
    "at",
    "version",
    "sha256",
    "permissionSet",
    "references"
   ],
   "additionalProperties": false
  },
  "tableKey": {
   "type": "object",
   "properties": {
    "columns": {
     "type": "array",
     "minItems": 1,
     "items": {
      "type": "string"
     }
    },
    "ignoresDuplicates": {
     "type": "boolean"
    }
   },
   "required": [
    "columns"
   ],
   "additionalProperties": false
  },
  "field": {
   "type": "object",
   "properties": {
    "name": {
     "type": "string"
    },
    "unnamed": {
     "const": true
    },
    "description": {
     "type": "string",
     "minLength": 1
    },
    "type": {
     "$ref": "#/$defs/type"
    },
    "presence": {
     "enum": [
      "always",
      "omitted-when-null",
      "optional"
     ]
    },
    "mayBeRequired": {
     "const": true
    },
    "nullable": {
     "type": "boolean"
    },
    "nullableBecause": {
     "$ref": "#/$defs/reasons"
    },
    "reads": {
     "type": "array",
     "items": {
      "$ref": "#/$defs/keyRead"
     },
     "minItems": 1
    },
    "from": {
     "$ref": "#/$defs/from"
    },
    "sides": {
     "type": "object",
     "properties": {
      "baseline": {
       "$ref": "#/$defs/side"
      },
      "candidate": {
       "$ref": "#/$defs/side"
      }
     },
     "additionalProperties": false,
     "minProperties": 1
    }
   },
   "required": [
    "type",
    "presence",
    "nullable"
   ],
   "additionalProperties": false,
   "anyOf": [
    {
     "type": "object",
     "properties": {
      "nullable": {
       "const": true
      },
      "nullableBecause": true
     },
     "required": [
      "nullable",
      "nullableBecause"
     ]
    },
    {
     "type": "object",
     "properties": {
      "nullable": {
       "const": false
      }
     },
     "required": [
      "nullable"
     ],
     "not": {
      "type": "object",
      "properties": {
       "nullableBecause": true
      },
      "required": [
       "nullableBecause"
      ]
     }
    }
   ],
   "not": {
    "type": "object",
    "not": {
     "type": "object",
     "anyOf": [
      {
       "type": "object",
       "properties": {
        "name": true
       },
       "required": [
        "name"
       ]
      },
      {
       "type": "object",
       "properties": {
        "unnamed": true
       },
       "required": [
        "unnamed"
       ]
      }
     ]
    }
   },
   "dependentSchemas": {
    "unnamed": {
     "type": "object",
     "not": {
      "type": "object",
      "properties": {
       "name": true
      },
      "required": [
       "name"
      ]
     }
    },
    "mayBeRequired": {
     "type": "object",
     "properties": {
      "presence": {
       "const": "optional"
      }
     }
    }
   }
  },
  "from": {
   "type": "array",
   "items": {
    "$ref": "#/$defs/sourceColumn"
   },
   "minItems": 1
  },
  "keyRead": {
   "type": "object",
   "properties": {
    "by": {
     "enum": [
      "with-column",
      "json-value",
      "object"
     ]
    },
    "type": {
     "$ref": "#/$defs/scalar"
    },
    "collation": {
     "type": "string"
    },
    "certain": {
     "const": true
    }
   },
   "required": [
    "by"
   ],
   "additionalProperties": false,
   "anyOf": [
    {
     "type": "object",
     "properties": {
      "by": {
       "const": "with-column"
      }
     },
     "required": [
      "by"
     ]
    },
    {
     "type": "object",
     "properties": {
      "by": {
       "const": "json-value"
      },
      "type": true
     },
     "required": [
      "by",
      "type"
     ],
     "not": {
      "type": "object",
      "properties": {
       "collation": true
      },
      "required": [
       "collation"
      ]
     }
    },
    {
     "type": "object",
     "properties": {
      "by": {
       "const": "object"
      }
     },
     "required": [
      "by"
     ],
     "not": {
      "anyOf": [
       {
        "type": "object",
        "properties": {
         "type": true
        },
        "required": [
         "type"
        ]
       },
       {
        "type": "object",
        "properties": {
         "collation": true
        },
        "required": [
         "collation"
        ]
       }
      ]
     }
    }
   ]
  },
  "sourceColumn": {
   "type": "object",
   "properties": {
    "column": {
     "type": "string"
    },
    "sql": {
     "type": "string"
    },
    "at": {
     "type": "string"
    }
   },
   "required": [
    "column",
    "at"
   ],
   "additionalProperties": false
  },
  "side": {
   "type": "object",
   "properties": {
    "presence": {
     "enum": [
      "always",
      "omitted-when-null",
      "optional"
     ]
    },
    "nullable": {
     "type": "boolean"
    },
    "nullableBecause": {
     "$ref": "#/$defs/reasons"
    },
    "sql": {
     "type": "string"
    },
    "from": {
     "$ref": "#/$defs/from"
    }
   },
   "required": [
    "presence",
    "nullable"
   ],
   "additionalProperties": false,
   "anyOf": [
    {
     "type": "object",
     "properties": {
      "nullable": {
       "const": true
      },
      "nullableBecause": true
     },
     "required": [
      "nullable",
      "nullableBecause"
     ]
    },
    {
     "type": "object",
     "properties": {
      "nullable": {
       "const": false
      }
     },
     "required": [
      "nullable"
     ],
     "not": {
      "type": "object",
      "properties": {
       "nullableBecause": true
      },
      "required": [
       "nullableBecause"
      ]
     }
    }
   ]
  },
  "reasons": {
   "type": "array",
   "items": {
    "$ref": "#/$defs/reason"
   },
   "minItems": 1
  },
  "reason": {
   "type": "object",
   "properties": {
    "rule": {
     "enum": [
      "nullable-column",
      "unmatched-row",
      "unmatched-lateral-row",
      "empty-subquery",
      "all-fields-null",
      "empty-aggregate",
      "function-result",
      "parameter",
      "null-input",
      "no-rows",
      "not-run",
      "variable",
      "count-overflow",
      "arithmetic-overflow",
      "precision-loss",
      "failed-conversion",
      "subtotal-row",
      "missing-for-action",
      "proposed-row",
      "no-branch-matched",
      "null-literal",
      "out-of-range",
      "read-twice",
      "null-when-equal",
      "json-null-or-absent",
      "empty-frame",
      "window-edge",
      "domain-error",
      "too-few-values",
      "unknown",
      "declared",
      "not-in-both",
      "xml-value",
      "session-state",
      "computed-again",
      "key-unusable"
     ]
    },
    "at": {
     "type": "string"
    },
    "detail": {
     "type": "string"
    }
   },
   "required": [
    "rule",
    "at"
   ],
   "additionalProperties": false
  },
  "type": {
   "anyOf": [
    {
     "$ref": "#/$defs/ref"
    },
    {
     "$ref": "#/$defs/scalar"
    },
    {
     "$ref": "#/$defs/array"
    },
    {
     "$ref": "#/$defs/tuple"
    },
    {
     "$ref": "#/$defs/record"
    },
    {
     "$ref": "#/$defs/union"
    },
    {
     "$ref": "#/$defs/jsonText"
    },
    {
     "$ref": "#/$defs/anyJson"
    },
    {
     "$ref": "#/$defs/import"
    },
    {
     "$ref": "#/$defs/unknownType"
    }
   ]
  },
  "ref": {
   "type": "object",
   "properties": {
    "ref": {
     "type": "string"
    }
   },
   "required": [
    "ref"
   ],
   "additionalProperties": false
  },
  "scalar": {
   "type": "object",
   "properties": {
    "kind": {
     "enum": [
      "string",
      "number",
      "boolean",
      "date",
      "time",
      "datetime",
      "uuid",
      "bytes",
      "xml"
     ]
    },
    "format": {
     "enum": [
      "uint8",
      "int16",
      "int32",
      "int64",
      "decimal",
      "float",
      "local",
      "offset"
     ]
    },
    "sql": {
     "type": "string"
    },
    "length": {
     "$ref": "#/$defs/length"
    },
    "maxLength": {
     "$ref": "#/$defs/length"
    },
    "minLength": {
     "$ref": "#/$defs/minLength"
    },
    "digits": {
     "$ref": "#/$defs/digits"
    },
    "min": {
     "$ref": "#/$defs/bound"
    },
    "max": {
     "$ref": "#/$defs/bound"
    },
    "values": {
     "$ref": "#/$defs/values"
    },
    "whole": {
     "$ref": "#/$defs/whole"
    },
    "step": {
     "$ref": "#/$defs/step"
    }
   },
   "required": [
    "kind"
   ],
   "additionalProperties": false,
   "not": {
    "type": "object",
    "properties": {
     "length": true,
     "maxLength": true
    },
    "required": [
     "length",
     "maxLength"
    ]
   },
   "dependentSchemas": {
    "whole": {
     "type": "object",
     "properties": {
      "kind": {
       "const": "number"
      }
     }
    },
    "step": {
     "type": "object",
     "properties": {
      "kind": {
       "const": "number"
      }
     }
    }
   },
   "anyOf": [
    {
     "properties": {
      "kind": {
       "not": {
        "enum": [
         "bytes",
         "xml"
        ]
       }
      }
     }
    },
    {
     "type": "object",
     "not": {
      "type": "object",
      "anyOf": [
       {
        "type": "object",
        "properties": {
         "format": true
        },
        "required": [
         "format"
        ]
       },
       {
        "type": "object",
        "properties": {
         "minLength": true
        },
        "required": [
         "minLength"
        ]
       },
       {
        "type": "object",
        "properties": {
         "digits": true
        },
        "required": [
         "digits"
        ]
       },
       {
        "type": "object",
        "properties": {
         "min": true
        },
        "required": [
         "min"
        ]
       },
       {
        "type": "object",
        "properties": {
         "max": true
        },
        "required": [
         "max"
        ]
       },
       {
        "type": "object",
        "properties": {
         "values": true
        },
        "required": [
         "values"
        ]
       }
      ]
     },
     "properties": {
      "kind": {
       "const": "bytes"
      },
      "length": {
       "type": "object",
       "properties": {
        "unit": {
         "const": "bytes"
        }
       },
       "not": {
        "type": "object",
        "properties": {
         "encoding": true
        },
        "required": [
         "encoding"
        ]
       }
      },
      "maxLength": {
       "type": "object",
       "properties": {
        "unit": {
         "const": "bytes"
        }
       },
       "not": {
        "type": "object",
        "properties": {
         "encoding": true
        },
        "required": [
         "encoding"
        ]
       }
      }
     }
    },
    {
     "type": "object",
     "not": {
      "type": "object",
      "anyOf": [
       {
        "type": "object",
        "properties": {
         "length": true
        },
        "required": [
         "length"
        ]
       },
       {
        "type": "object",
        "properties": {
         "maxLength": true
        },
        "required": [
         "maxLength"
        ]
       },
       {
        "type": "object",
        "properties": {
         "format": true
        },
        "required": [
         "format"
        ]
       },
       {
        "type": "object",
        "properties": {
         "minLength": true
        },
        "required": [
         "minLength"
        ]
       },
       {
        "type": "object",
        "properties": {
         "digits": true
        },
        "required": [
         "digits"
        ]
       },
       {
        "type": "object",
        "properties": {
         "min": true
        },
        "required": [
         "min"
        ]
       },
       {
        "type": "object",
        "properties": {
         "max": true
        },
        "required": [
         "max"
        ]
       },
       {
        "type": "object",
        "properties": {
         "values": true
        },
        "required": [
         "values"
        ]
       }
      ]
     },
     "properties": {
      "kind": {
       "const": "xml"
      }
     }
    }
   ]
  },
  "length": {
   "type": "object",
   "properties": {
    "value": {
     "type": "integer",
     "minimum": 0,
     "maximum": 2147483647
    },
    "unit": {
     "enum": [
      "utf16",
      "bytes",
      "code-points"
     ]
    },
    "encoding": {
     "enum": [
      "single-byte",
      "utf-8",
      "double-byte"
     ]
    },
    "from": {
     "$ref": "#/$defs/factSource"
    }
   },
   "required": [
    "value",
    "unit",
    "from"
   ],
   "additionalProperties": false
  },
  "minLength": {
   "type": "object",
   "properties": {
    "value": {
     "type": "integer",
     "minimum": 0,
     "maximum": 2147483647
    },
    "unit": {
     "const": "code-points"
    },
    "from": {
     "$ref": "#/$defs/factSource"
    }
   },
   "required": [
    "value",
    "from"
   ],
   "additionalProperties": false
  },
  "digits": {
   "type": "object",
   "properties": {
    "precision": {
     "type": "integer",
     "minimum": 0,
     "maximum": 2147483647
    },
    "scale": {
     "type": "integer",
     "minimum": 0,
     "maximum": 2147483647
    },
    "from": {
     "$ref": "#/$defs/factSource"
    }
   },
   "required": [
    "precision",
    "scale",
    "from"
   ],
   "additionalProperties": false
  },
  "noNewNullRule": {
   "allOf": [
    {
     "if": {
      "type": "object"
     },
     "then": {
      "type": "object",
      "properties": {
       "rule": {
        "not": {
         "enum": [
          "proposed-row",
          "key-unusable"
         ]
        }
       }
      },
      "additionalProperties": {
       "$ref": "#/$defs/noNewNullRule"
      }
     }
    },
    {
     "if": {
      "type": "array"
     },
     "then": {
      "type": "array",
      "items": {
       "$ref": "#/$defs/noNewNullRule"
      }
     }
    }
   ]
  },
  "noRefused": {
   "allOf": [
    {
     "if": {
      "type": "object"
     },
     "then": {
      "type": "object",
      "properties": {
       "reason": {
        "not": {
         "const": "refused"
        }
       }
      },
      "additionalProperties": {
       "$ref": "#/$defs/noRefused"
      }
     }
    },
    {
     "if": {
      "type": "array"
     },
     "then": {
      "type": "array",
      "items": {
       "$ref": "#/$defs/noRefused"
      }
     }
    }
   ]
  },
  "noWholeOrStep": {
   "type": "object",
   "not": {
    "type": "object",
    "anyOf": [
     {
      "type": "object",
      "properties": {
       "whole": true
      },
      "required": [
       "whole"
      ]
     },
     {
      "type": "object",
      "properties": {
       "step": true
      },
      "required": [
       "step"
      ]
     }
    ]
   },
   "allOf": [
    {
     "if": {
      "type": "object",
      "properties": {
       "kind": {
        "const": "array"
       }
      },
      "required": [
       "kind"
      ]
     },
     "then": {
      "type": "object",
      "properties": {
       "items": {
        "$ref": "#/$defs/noWholeOrStep"
       }
      }
     }
    },
    {
     "if": {
      "type": "object",
      "properties": {
       "kind": {
        "const": "tuple"
       }
      },
      "required": [
       "kind"
      ]
     },
     "then": {
      "type": "object",
      "properties": {
       "items": {
        "type": "array",
        "items": {
         "type": "object",
         "properties": {
          "type": {
           "$ref": "#/$defs/noWholeOrStep"
          }
         }
        }
       }
      }
     }
    },
    {
     "if": {
      "type": "object",
      "properties": {
       "kind": {
        "const": "record"
       }
      },
      "required": [
       "kind"
      ]
     },
     "then": {
      "type": "object",
      "properties": {
       "values": {
        "$ref": "#/$defs/noWholeOrStep"
       }
      }
     }
    },
    {
     "if": {
      "type": "object",
      "properties": {
       "kind": {
        "const": "union"
       }
      },
      "required": [
       "kind"
      ]
     },
     "then": {
      "type": "object",
      "properties": {
       "variants": {
        "type": "array",
        "items": {
         "$ref": "#/$defs/noWholeOrStep"
        }
       }
      }
     }
    },
    {
     "if": {
      "type": "object",
      "properties": {
       "kind": {
        "const": "json-text"
       }
      },
      "required": [
       "kind"
      ]
     },
     "then": {
      "type": "object",
      "properties": {
       "content": {
        "$ref": "#/$defs/noWholeOrStep"
       }
      }
     }
    }
   ]
  },
  "whole": {
   "type": "object",
   "properties": {
    "from": {
     "$ref": "#/$defs/factSource"
    }
   },
   "required": [
    "from"
   ],
   "additionalProperties": false
  },
  "step": {
   "type": "object",
   "properties": {
    "value": {
     "type": "number",
     "exclusiveMinimum": 0
    },
    "from": {
     "$ref": "#/$defs/factSource"
    }
   },
   "required": [
    "value",
    "from"
   ],
   "additionalProperties": false
  },
  "bound": {
   "type": "object",
   "properties": {
    "value": {
     "type": "number"
    },
    "inclusive": {
     "type": "boolean"
    },
    "from": {
     "$ref": "#/$defs/factSource"
    }
   },
   "required": [
    "value",
    "inclusive",
    "from"
   ],
   "additionalProperties": false
  },
  "values": {
   "type": "object",
   "properties": {
    "match": {
     "enum": [
      "exact",
      "collation",
      "padded",
      "canonical"
     ]
    },
    "items": {
     "type": "array",
     "items": {
      "anyOf": [
       {
        "type": "string"
       },
       {
        "type": "number"
       }
      ]
     }
    },
    "from": {
     "type": "array",
     "items": {
      "$ref": "#/$defs/factSource"
     }
    },
    "fold": {
     "type": "string"
    }
   },
   "required": [
    "match",
    "items",
    "from"
   ],
   "additionalProperties": false,
   "anyOf": [
    {
     "type": "object",
     "properties": {
      "match": {
       "const": "canonical"
      },
      "fold": true
     },
     "required": [
      "match",
      "fold"
     ]
    },
    {
     "type": "object",
     "properties": {
      "match": {
       "not": {
        "const": "canonical"
       }
      }
     },
     "required": [
      "match"
     ],
     "not": {
      "type": "object",
      "properties": {
       "fold": true
      },
      "required": [
       "fold"
      ]
     }
    }
   ]
  },
  "fold": {
   "type": "object",
   "properties": {
    "ignored": {
     "type": "string"
    },
    "classes": {
     "type": "object",
     "additionalProperties": {
      "type": "string",
      "minLength": 1
     }
    }
   },
   "required": [
    "ignored",
    "classes"
   ],
   "additionalProperties": false
  },
  "factSource": {
   "type": "object",
   "properties": {
    "type": {
     "type": "string"
    },
    "check": {
     "type": "string"
    },
    "engine": {
     "type": "string"
    },
    "expression": {
     "type": "string"
    },
    "declared": {
     "type": "string"
    },
    "xml-schema": {
     "type": "string"
    },
    "filter": {
     "type": "string"
    }
   },
   "additionalProperties": false,
   "maxProperties": 1,
   "anyOf": [
    {
     "type": "object",
     "properties": {
      "type": true
     },
     "required": [
      "type"
     ]
    },
    {
     "type": "object",
     "properties": {
      "check": true
     },
     "required": [
      "check"
     ]
    },
    {
     "type": "object",
     "properties": {
      "engine": true
     },
     "required": [
      "engine"
     ]
    },
    {
     "type": "object",
     "properties": {
      "expression": true
     },
     "required": [
      "expression"
     ]
    },
    {
     "type": "object",
     "properties": {
      "declared": true
     },
     "required": [
      "declared"
     ]
    },
    {
     "type": "object",
     "properties": {
      "xml-schema": true
     },
     "required": [
      "xml-schema"
     ]
    },
    {
     "type": "object",
     "properties": {
      "filter": true
     },
     "required": [
      "filter"
     ]
    }
   ]
  },
  "array": {
   "type": "object",
   "properties": {
    "kind": {
     "const": "array"
    },
    "items": {
     "$ref": "#/$defs/type"
    },
    "itemsNullable": {
     "type": "boolean"
    },
    "itemsNullableBecause": {
     "$ref": "#/$defs/reasons"
    },
    "itemsMayBeNonNull": {
     "const": true
    },
    "minItems": {
     "type": "integer",
     "minimum": 0,
     "maximum": 2147483647
    },
    "maxItems": {
     "type": "integer",
     "minimum": 0,
     "maximum": 2147483647
    }
   },
   "required": [
    "kind",
    "items"
   ],
   "additionalProperties": false,
   "anyOf": [
    {
     "type": "object",
     "properties": {
      "itemsNullable": {
       "const": true
      },
      "itemsNullableBecause": true
     },
     "required": [
      "itemsNullable",
      "itemsNullableBecause"
     ]
    },
    {
     "type": "object",
     "properties": {
      "itemsNullable": {
       "const": false
      }
     },
     "not": {
      "type": "object",
      "properties": {
       "itemsNullableBecause": true
      },
      "required": [
       "itemsNullableBecause"
      ]
     }
    }
   ],
   "dependentSchemas": {
    "itemsMayBeNonNull": {
     "type": "object",
     "properties": {
      "itemsNullable": {
       "const": true
      }
     },
     "required": [
      "itemsNullable"
     ]
    }
   }
  },
  "tuple": {
   "type": "object",
   "properties": {
    "kind": {
     "const": "tuple"
    },
    "items": {
     "type": "array",
     "items": {
      "$ref": "#/$defs/element"
     }
    }
   },
   "required": [
    "kind",
    "items"
   ],
   "additionalProperties": false
  },
  "element": {
   "type": "object",
   "properties": {
    "type": {
     "$ref": "#/$defs/type"
    },
    "nullable": {
     "type": "boolean"
    },
    "nullableBecause": {
     "$ref": "#/$defs/reasons"
    }
   },
   "required": [
    "type",
    "nullable"
   ],
   "additionalProperties": false,
   "anyOf": [
    {
     "type": "object",
     "properties": {
      "nullable": {
       "const": true
      },
      "nullableBecause": true
     },
     "required": [
      "nullable",
      "nullableBecause"
     ]
    },
    {
     "type": "object",
     "properties": {
      "nullable": {
       "const": false
      }
     },
     "required": [
      "nullable"
     ],
     "not": {
      "type": "object",
      "properties": {
       "nullableBecause": true
      },
      "required": [
       "nullableBecause"
      ]
     }
    }
   ]
  },
  "record": {
   "type": "object",
   "properties": {
    "kind": {
     "const": "record"
    },
    "values": {
     "$ref": "#/$defs/type"
    },
    "valuesNullable": {
     "type": "boolean"
    },
    "valuesNullableBecause": {
     "$ref": "#/$defs/reasons"
    }
   },
   "required": [
    "kind",
    "values",
    "valuesNullable"
   ],
   "additionalProperties": false,
   "anyOf": [
    {
     "type": "object",
     "properties": {
      "valuesNullable": {
       "const": true
      },
      "valuesNullableBecause": true
     },
     "required": [
      "valuesNullable",
      "valuesNullableBecause"
     ]
    },
    {
     "type": "object",
     "properties": {
      "valuesNullable": {
       "const": false
      }
     },
     "required": [
      "valuesNullable"
     ],
     "not": {
      "type": "object",
      "properties": {
       "valuesNullableBecause": true
      },
      "required": [
       "valuesNullableBecause"
      ]
     }
    }
   ]
  },
  "union": {
   "type": "object",
   "properties": {
    "kind": {
     "const": "union"
    },
    "variants": {
     "type": "array",
     "items": {
      "$ref": "#/$defs/type"
     },
     "minItems": 2
    }
   },
   "required": [
    "kind",
    "variants"
   ],
   "additionalProperties": false
  },
  "jsonText": {
   "type": "object",
   "properties": {
    "kind": {
     "const": "json-text"
    },
    "content": {
     "$ref": "#/$defs/type"
    }
   },
   "required": [
    "kind"
   ],
   "additionalProperties": false
  },
  "anyJson": {
   "type": "object",
   "properties": {
    "kind": {
     "const": "any-json"
    },
    "objectOrArray": {
     "type": "boolean"
    }
   },
   "required": [
    "kind"
   ],
   "additionalProperties": false
  },
  "columnDeclaration": {
   "type": "object",
   "properties": {
    "column": {
     "type": "string"
    },
    "schema": {
     "type": "string"
    },
    "pointer": {
     "type": "string"
    },
    "files": {
     "type": "object",
     "minProperties": 1,
     "additionalProperties": {
      "type": "string",
      "pattern": "^[0-9a-f]{64}$"
     }
    }
   },
   "required": [
    "column",
    "schema",
    "files"
   ],
   "additionalProperties": false
  },
  "endpointDeclaration": {
   "type": "object",
   "properties": {
    "method": {
     "enum": [
      "GET",
      "POST",
      "PUT",
      "PATCH",
      "DELETE"
     ]
    },
    "url": {
     "type": "string"
    },
    "schema": {
     "type": "string"
    },
    "pointer": {
     "type": "string"
    },
    "files": {
     "type": "object",
     "minProperties": 1,
     "additionalProperties": {
      "type": "string",
      "pattern": "^[0-9a-f]{64}$"
     }
    },
    "document": {
     "$ref": "#/$defs/serviceDocument"
    }
   },
   "required": [
    "method",
    "url",
    "schema",
    "files"
   ],
   "additionalProperties": false
  },
  "serviceDocument": {
   "type": "object",
   "properties": {
    "url": {
     "type": "string"
    },
    "openapi": {
     "type": "string"
    }
   },
   "required": [
    "url",
    "openapi"
   ],
   "additionalProperties": false
  },
  "parameterDeclaration": {
   "type": "object",
   "properties": {
    "parameter": {
     "type": "string"
    },
    "schema": {
     "type": "string"
    },
    "pointer": {
     "type": "string"
    },
    "files": {
     "type": "object",
     "minProperties": 1,
     "additionalProperties": {
      "type": "string",
      "pattern": "^[0-9a-f]{64}$"
     }
    }
   },
   "required": [
    "parameter",
    "schema",
    "files"
   ],
   "additionalProperties": false
  },
  "functionDeclaration": {
   "type": "object",
   "properties": {
    "function": {
     "type": "string"
    },
    "column": {
     "type": "string"
    },
    "schema": {
     "type": "string"
    },
    "pointer": {
     "type": "string"
    },
    "files": {
     "type": "object",
     "minProperties": 1,
     "additionalProperties": {
      "type": "string",
      "pattern": "^[0-9a-f]{64}$"
     }
    }
   },
   "required": [
    "function",
    "schema",
    "files"
   ],
   "additionalProperties": false
  },
  "import": {
   "type": "object",
   "properties": {
    "kind": {
     "const": "import"
    },
    "name": {
     "type": "string"
    },
    "from": {
     "type": "string"
    }
   },
   "required": [
    "kind",
    "name",
    "from"
   ],
   "additionalProperties": false
  },
  "unknownType": {
   "type": "object",
   "properties": {
    "kind": {
     "const": "unknown"
    },
    "reason": {
     "enum": [
      "unsupported-statement",
      "external-code",
      "redefined",
      "unsupported-query",
      "unsupported-expression",
      "unsupported-source",
      "unsupported-sql-type",
      "unresolved-table",
      "unresolved-column",
      "unnamed-column",
      "duplicate-column",
      "unresolved-recursion",
      "json-shape-unknown",
      "caller-temp-table",
      "varying-results",
      "dynamic-sql",
      "procedure-variable",
      "system-procedure",
      "missing-procedure",
      "ambiguous-procedure",
      "trigger-results",
      "hidden-column",
      "encrypted-definition",
      "sqlcmd-variable",
      "undecided-parameter",
      "refused"
     ]
    }
   },
   "required": [
    "kind",
    "reason"
   ],
   "additionalProperties": false
  },
  "unknown": {
   "type": "object",
   "properties": {
    "object": {
     "type": "string"
    },
    "path": {
     "type": "string"
    },
    "reason": {
     "enum": [
      "unsupported-statement",
      "external-code",
      "redefined",
      "unsupported-query",
      "unsupported-expression",
      "unsupported-source",
      "unsupported-sql-type",
      "unresolved-table",
      "unresolved-column",
      "unnamed-column",
      "duplicate-column",
      "unresolved-recursion",
      "json-shape-unknown",
      "caller-temp-table",
      "varying-results",
      "dynamic-sql",
      "procedure-variable",
      "system-procedure",
      "missing-procedure",
      "ambiguous-procedure",
      "trigger-results",
      "hidden-column",
      "encrypted-definition",
      "sqlcmd-variable",
      "undecided-parameter",
      "refused"
     ]
    },
    "detail": {
     "type": "string"
    },
    "at": {
     "type": "string"
    }
   },
   "required": [
    "object",
    "path",
    "reason",
    "detail",
    "at"
   ],
   "additionalProperties": false
  },
  "override": {
   "type": "object",
   "properties": {
    "object": {
     "type": "string"
    },
    "path": {
     "type": "string"
    },
    "setting": {
     "enum": [
      "not-null",
      "type",
      "exact-values",
      "results",
      "column-json",
      "endpoint-json",
      "parameter-json",
      "function-json"
     ]
    },
    "via": {
     "type": "string"
    },
    "why": {
     "type": "string"
    }
   },
   "required": [
    "object",
    "path",
    "setting"
   ],
   "additionalProperties": false
  }
 }
});
